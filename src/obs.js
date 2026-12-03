const { OBSWebSocket } = require("obs-websocket-js");
const fs = require("fs");
const path = require("path");

function createObsManager(config, sandbox) {
  const obsConfig = config.obs;
  const instances = [];

  function delay(ms) {
    return new Promise((resolve) => setTimeout(resolve, ms));
  }

  // Диагностика долгих запросов: не прерывает запрос, только сообщает,
  // если OBS не отвечает на конкретную команду дольше 10 секунд.
  async function obsCallWithWatchdog(obs, name, requestType, requestData) {
    const startedAt = Date.now();
    const warningTimer = setTimeout(() => {
      console.warn(
        `[OBS DEBUG ${name}] Запрос ${requestType} выполняется больше 10 секунд; OBS пока не ответил.`,
      );
    }, 10000);

    try {
      const result = await obs.call(requestType, requestData);
      console.log(
        `[OBS DEBUG ${name}] Запрос ${requestType} выполнен за ${Date.now() - startedAt} мс.`,
      );
      return result;
    } catch (error) {
      console.error(
        `[OBS DEBUG ${name}] Ошибка запроса ${requestType} через ${Date.now() - startedAt} мс: ${error.message || error}`,
      );
      throw error;
    } finally {
      clearTimeout(warningTimer);
    }
  }

  function getInstanceCredentials(index) {
    return {
      port: obsConfig.basePort + index,
      password: `${obsConfig.password}_${index + 1}`,
    };
  }

  async function connectToObs(name, port, password) {
    const obs = new OBSWebSocket();
    const address = `ws://127.0.0.1:${port}`;

    const maxAttempts = 30;
    const retryDelay = 1000;

    for (let attempt = 1; attempt <= maxAttempts; attempt++) {
      try {
        console.log(
          `Подключаемся к OBS ${name} (${attempt}/${maxAttempts})...`,
        );

        await obs.connect(address, password);

        const version = await obs.call("GetVersion");

        console.log(`OBS ${name} успешно подключён.`);
        console.log(`Версия OBS: ${version.obsVersion}`);
        console.log(`WebSocket: ${version.obsWebSocketVersion}`);

        return obs;
      } catch (error) {
        if (attempt === maxAttempts) {
          try {
            await obs.disconnect();
          } catch {
            // Соединение могло не установиться.
          }

          throw new Error(
            `Не удалось подключиться к OBS ${name}: ${error.message || error}`,
          );
        }

        await delay(retryDelay);
      }
    }

    throw new Error(`Не удалось подключиться к OBS ${name}.`);
  }

  async function inspectObsCapabilities(obs, name) {
    console.log(`\n=== НАСТРОЙКА OBS ${name} ===`);

    const recordStatus = await obsCallWithWatchdog(obs, name, "GetRecordStatus");
    const streamStatus = await obsCallWithWatchdog(obs, name, "GetStreamStatus");

    console.log("\nТекущий статус записи:");
    console.log(JSON.stringify(recordStatus, null, 2));

    console.log("\nТекущий статус трансляции:");
    console.log(JSON.stringify(streamStatus, null, 2));

    const videoSettings = await obsCallWithWatchdog(obs, name, "GetVideoSettings");

    const correctSettings =
      videoSettings.baseWidth === 1440 &&
      videoSettings.baseHeight === 1080 &&
      videoSettings.outputWidth === 1440 &&
      videoSettings.outputHeight === 1080 &&
      videoSettings.fpsNumerator === 60 &&
      videoSettings.fpsDenominator === 1;

    if (correctSettings) {
      console.log("Разрешение OBS уже настроено: 1440x1080, 60 FPS.");
    } else {
      if (recordStatus.outputActive || streamStatus.outputActive) {
        throw new Error(
          `OBS ${name}: видеовыход активен, а параметры холста отличаются от требуемых. ` +
            "Остановите запись или трансляцию и повторите запуск.",
        );
      }

      await obsCallWithWatchdog(obs, name, "SetVideoSettings", {
        baseWidth: 1440,
        baseHeight: 1080,
        outputWidth: 1440,
        outputHeight: 1080,
        fpsNumerator: 60,
        fpsDenominator: 1,
      });

      console.log("Разрешение OBS установлено: 1440x1080, 60 FPS.");
    }

    const sceneName = `PvZ_Recording_${name}`;
    const inputName = `PvZ_Window_${name}`;

    // Создаём сцену, если её ещё нет.
    console.log(`[OBS DEBUG ${name}] Запрашиваем список сцен...`);
    const sceneList = await obsCallWithWatchdog(obs, name, "GetSceneList");
    console.log(`[OBS DEBUG ${name}] Список сцен получен: ${sceneList.scenes.length} шт.`);

    if (!sceneList.scenes.some((scene) => scene.sceneName === sceneName)) {
      console.log(`[OBS DEBUG ${name}] Создаём сцену ${sceneName}...`);
      await obsCallWithWatchdog(obs, name, "CreateScene", { sceneName });
      console.log(`[OBS DEBUG ${name}] Сцена создана.`);
      console.log(`Создана сцена: ${sceneName}`);
    }

    // Создаём источник захвата окна.
    console.log(`[OBS DEBUG ${name}] Запрашиваем список источников...`);
    const inputList = await obsCallWithWatchdog(obs, name, "GetInputList");
    console.log(`[OBS DEBUG ${name}] Список источников получен: ${inputList.inputs.length} шт.`);

    if (!inputList.inputs.some((input) => input.inputName === inputName)) {
      console.log(`[OBS DEBUG ${name}] Создаём источник ${inputName}...`);
      await obsCallWithWatchdog(obs, name, "CreateInput", {
        sceneName,
        inputName,
        inputKind: "window_capture",
        inputSettings: {
          cursor: false,
          client_area: true,
        },
        sceneItemEnabled: true,
      });

      console.log(`[OBS DEBUG ${name}] Источник создан.`);
      console.log(`Создан источник: ${inputName}`);
    }

    // Настраиваем захват окна PvZ.
    console.log(`[OBS DEBUG ${name}] Настраиваем параметры захвата окна...`);
    await obsCallWithWatchdog(obs, name, "SetInputSettings", {
      inputName,
      inputSettings: {
        window: "Plants vs. Zombies:MainWindow:PlantsVsZombies.exe",
        cursor: false,
        client_area: true,
      },
      overlay: true,
    });
    console.log(`[OBS DEBUG ${name}] Параметры захвата окна применены.`);

    console.log(`[OBS DEBUG ${name}] Получаем ID элемента сцены...`);
    const sceneItem = await obsCallWithWatchdog(obs, name, "GetSceneItemId", {
      sceneName,
      sourceName: inputName,
    });

    console.log(`[OBS DEBUG ${name}] Настраиваем трансформацию источника...`);
    await obsCallWithWatchdog(obs, name, "SetSceneItemTransform", {
      sceneName,
      sceneItemId: sceneItem.sceneItemId,
      sceneItemTransform: {
        alignment: 5,
        positionX: 0,
        positionY: 0,
        boundsType: "OBS_BOUNDS_STRETCH",
        boundsWidth: 1440,
        boundsHeight: 1080,
        boundsAlignment: 5,
      },
    });

    console.log(`[OBS DEBUG ${name}] Трансформация источника применена.`);

    // Выбираем созданную сцену для записи.
    console.log(`[OBS DEBUG ${name}] Выбираем сцену для записи...`);
    await obsCallWithWatchdog(obs, name, "SetCurrentProgramScene", {
      sceneName,
    });
    console.log(`[OBS DEBUG ${name}] Сцена выбрана.`);

    console.log(`Сцена ${sceneName} выбрана для записи.`)
    console.log("Захват игры настроен.");

    // Настраиваем Hybrid MP4, если запись сейчас не идёт.
    const currentRecordStatus = await obsCallWithWatchdog(obs, name, "GetRecordStatus");

    if (!currentRecordStatus.outputActive) {
      await obsCallWithWatchdog(obs, name, "SetProfileParameter", {
        parameterCategory: "SimpleOutput",
        parameterName: "RecFormat2",
        parameterValue: "hybrid_mp4",
      });
    }

    const format = await obsCallWithWatchdog(obs, name, "GetProfileParameter", {
      parameterCategory: "SimpleOutput",
      parameterName: "RecFormat2",
    });

    console.log(`Формат записи: ${format.parameterValue}`);

    // Создаём отдельную папку для каждой песочницы.
    const recordingDirectory = path.resolve(
      process.cwd(),
      obsConfig.recordingPath || "./rec",
      name,
    );

    fs.mkdirSync(recordingDirectory, { recursive: true });

    // Меняем папку только если OBS не записывает.
    if (!currentRecordStatus.outputActive) {
      await obsCallWithWatchdog(obs, name, "SetRecordDirectory", {
        recordDirectory: recordingDirectory,
      });
    } else {
      console.log("Запись уже активна: текущую папку записи не изменяем.");
    }

    const directory = await obsCallWithWatchdog(obs, name, "GetRecordDirectory");

    console.log("Папка записи:");
    console.log(directory.recordDirectory);

    console.log(`\n=== НАСТРОЙКА OBS ${name} ЗАВЕРШЕНА ===\n`);
  }

  // Фаза 1: запускаем и полностью настраиваем OBS пакетами.
  // Следующий пакет начинается только после полной подготовки предыдущего.
  async function prepareAllInstances() {
    console.log("\n=== ФАЗА 1: ПАКЕТНАЯ ПОДГОТОВКА OBS ===\n");

    const batchSize = obsConfig.batchSize ?? 3;
    if (!Number.isInteger(batchSize) || batchSize < 1) {
      throw new Error("Размер пакета OBS (batchSize) должен быть целым числом больше нуля.");
    }

    const names = sandbox.sandboxNames;
    const failures = [];

    for (let offset = 0; offset < names.length; offset += batchSize) {
      const batch = names.slice(offset, offset + batchSize);
      const batchNumber = Math.floor(offset / batchSize) + 1;
      const totalBatches = Math.ceil(names.length / batchSize);
      console.log(`\n--- Пакет ${batchNumber}/${totalBatches}: ${batch.join(", ")} ---\n`);

      const results = await Promise.allSettled(batch.map(async (name) => {
        const index = names.indexOf(name);
        const { port, password } = getInstanceCredentials(index);
        console.log(`Подготавливаем OBS для ${name}...`);

        await sandbox.launchObsInSandbox(name, obsConfig.executable, port, password);
        await delay(obsConfig.launchDelay ?? 3000);

        const obs = await connectToObs(name, port, password);
        const instance = { name, obs, port };
        instances.push(instance);

        await inspectObsCapabilities(obs, name);
        console.log(`OBS ${name}: подготовка завершена.`);
        return instance;
      }));

      results.forEach((result,index) => {
        if(result.status==="rejected") failures.push({
          name:batch[index], error:result.reason?.message||String(result.reason)
        });
      });

      if(failures.length) {
        console.error("\nПодготовка пакета завершилась с ошибками:");
        for(const failure of failures) console.error(`- ${failure.name}: ${failure.error}`);
        await disconnectAll();
        throw new Error(`Подготовка OBS остановлена на пакете ${batchNumber}/${totalBatches}. Запись не запускалась.`);
      }

      console.log(`Пакет ${batchNumber}/${totalBatches} полностью подготовлен.`);
    }

    console.log("\nВсе экземпляры OBS успешно подготовлены.");
    return instances;
  }

  // Проверяем запись одного OBS независимо от остальных.
  async function waitForRecording(instance, maxAttempts = 60) {
    const { obs, name } = instance;
    let status;

    for (let attempt = 1; attempt <= maxAttempts; attempt++) {
      await delay(1000);

      status = await obs.call("GetRecordStatus");

      console.log(
        `OBS ${name}: проверка записи ${attempt}/${maxAttempts}: ` +
          `${status.outputActive ? "активна" : "не активна"}`,
      );

      if (status.outputActive) {
        console.log(`Запись OBS ${name} успешно запущена.`);
        console.log(`Продолжительность: ${status.outputTimecode}`);

        return {
          name,
          success: true,
          status,
        };
      }
    }

    throw new Error(
      `OBS ${name}: запись не перешла в активное состояние за ${maxAttempts} секунд. ` +
        `Последний статус: ${JSON.stringify(status)}`,
    );
  }

  // Фаза 2: одновременно отправляем StartRecord всем OBS.
  async function startAllRecordings() {
    console.log("\n=== ФАЗА 2: ОДНОВРЕМЕННЫЙ СТАРТ ЗАПИСИ ===\n");

    const readyInstances = [...instances];

    console.log(
      `Отправляем команды запуска записи ${readyInstances.length} экземплярам OBS...`,
    );

    // Все команды StartRecord отправляются параллельно.
    const startResults = await Promise.allSettled(
      readyInstances.map(async (instance) => {
        const { obs, name } = instance;

        const status = await obs.call("GetRecordStatus");

        if (status.outputActive) {
          console.log(`OBS ${name}: запись уже ведётся.`);
          return { instance, alreadyActive: true };
        }

        console.log(`Отправляем StartRecord для ${name}...`);

        await obs.call("StartRecord");

        console.log(`OBS ${name}: команда StartRecord отправлена.`);

        return { instance, alreadyActive: false };
      }),
    );

    const successfulStarts = [];
    const startFailures = [];

    startResults.forEach((result, index) => {
      if (result.status === "fulfilled") {
        successfulStarts.push(result.value);
      } else {
        const name = readyInstances[index].name;

        startFailures.push({
          name,
          error: result.reason?.message || String(result.reason),
        });
      }
    });

    console.log("\nВсе команды запуска обработаны.");
    console.log("Проверяем фактическое состояние записей...\n");

    // Ожидание активации также выполняется параллельно.
    const verificationResults = await Promise.allSettled(
      successfulStarts.map(({ instance }) => waitForRecording(instance, 60)),
    );

    const recordingResults = [];

    verificationResults.forEach((result, index) => {
      if (result.status === "fulfilled") {
        recordingResults.push(result.value);
      } else {
        const name = successfulStarts[index].instance.name;

        recordingResults.push({
          name,
          success: false,
          error: result.reason?.message || String(result.reason),
        });
      }
    });

    for (const failure of startFailures) {
      recordingResults.push({
        name: failure.name,
        success: false,
        error: failure.error,
      });
    }

    console.log("\n========== ИТОГ ЗАПУСКА ЗАПИСИ ==========");

    for (const result of recordingResults) {
      if (result.success) {
        console.log(`✓ ${result.name}: запись активна.`);
      } else {
        console.error(`✗ ${result.name}: ${result.error}`);
      }
    }

    const successfulCount = recordingResults.filter(
      (result) => result.success,
    ).length;

    const failedCount = recordingResults.length - successfulCount;

    console.log("-----------------------------------------");
    console.log(`Успешно запущено: ${successfulCount}`);
    console.log(`Ошибок: ${failedCount}`);
    console.log("=========================================\n");

    return recordingResults;
  }

  async function launchAllInstances() {
    if (!obsConfig?.enabled) {
      console.log("\nЗапуск OBS отключён в конфигурации.");
      return [];
    }

    if (!obsConfig.executable) {
      throw new Error("Не указан путь к OBS.");
    }

    if (!Number.isInteger(obsConfig.basePort) || obsConfig.basePort < 1) {
      throw new Error("Некорректный базовый порт OBS.");
    }

    if (!obsConfig.password) {
      throw new Error("Не указан пароль WebSocket OBS.");
    }

    console.log("\n=== ЗАПУСК OBS STUDIO И ЗАПИСИ ===\n");

    try {
      await prepareAllInstances();

      const recordingResults = await startAllRecordings();

      return recordingResults;
    } finally {
      // Закрываем WebSocket только после проверки всех записей.
      await disconnectAll();
    }
  }

  async function waitForFileReady(filePath, name, maxAttempts = 90) {
    let previousSize = -1;
    let stableChecks = 0;

    for (let attempt = 1; attempt <= maxAttempts; attempt++) {
      try {
        const stats = await fs.promises.stat(filePath);
        if (stats.isFile() && stats.size > 0 && stats.size === previousSize) {
          stableChecks += 1;
        } else {
          stableChecks = 0;
        }
        previousSize = stats.size;
        if (stats.isFile() && stats.size > 0 && stableChecks >= 3) {
          console.log(name + ": файл готов (" + (stats.size / 1024 / 1024).toFixed(2) + " MB).");
          return stats;
        }
      } catch (error) {
        if (error.code !== "ENOENT") throw error;
      }
      await delay(1000);
    }
    throw new Error(name + ": файл не появился или его размер не стабилизировался за " + maxAttempts + " секунд: " + filePath);
  }

  async function stopAllRecordings() {
    if (!obsConfig?.enabled) {
      console.log("OBS отключён в конфигурации.");
      return;
    }

    console.log("\n=== ОСТАНОВКА ЗАПИСИ И ПРОВЕРКА СОХРАНЕНИЯ ===\n");

    const results = await Promise.all(
      sandbox.sandboxNames.map(async (name, index) => {
        const credentials = getInstanceCredentials(index);
        let obs;

        try {
          console.log("\nПодключаемся к OBS " + name + "...");
          obs = await connectToObs(name, credentials.port, credentials.password);
          const status = await obs.call("GetRecordStatus");

          if (!status.outputActive) {
            throw new Error("Запись уже не активна. Подтвердить сохранение последнего файла через этот запуск невозможно.");
          }

          console.log("Останавливаем запись OBS " + name + "...");
          const stopResult = await obs.call("StopRecord");
          const outputPath = stopResult.outputPath;

          if (!outputPath) throw new Error("OBS не вернул outputPath после StopRecord.");
          console.log(name + ": OBS сообщил путь файла: " + outputPath);

          let stopped = false;
          let finalStatus;
          for (let attempt = 1; attempt <= 60; attempt++) {
            await delay(1000);
            finalStatus = await obs.call("GetRecordStatus");
            if (!finalStatus.outputActive) {
              stopped = true;
              break;
            }
          }
          if (!stopped) {
            throw new Error("OBS не подтвердил остановку за 60 секунд: " + JSON.stringify(finalStatus));
          }

          let sourcePath = path.resolve(outputPath);
          if (!fs.existsSync(sourcePath) && sandbox.getSandboxedPath) {
            const virtualPath = sandbox.getSandboxedPath(name, outputPath);
            if (virtualPath && fs.existsSync(virtualPath)) {
              sourcePath = virtualPath;
              console.log(name + ": файл найден внутри виртуальной папки Sandboxie.");
            }
          }

          await waitForFileReady(sourcePath, name);

          const targetDirectory = path.resolve(process.cwd(), obsConfig.recordingPath || "./rec", name);
          await fs.promises.mkdir(targetDirectory, { recursive: true });
          const targetPath = path.join(targetDirectory, path.basename(outputPath));

          if (path.resolve(sourcePath).toLowerCase() !== targetPath.toLowerCase()) {
            await fs.promises.copyFile(sourcePath, targetPath);
            await waitForFileReady(targetPath, name + " (копия)");
          }

          const finalStats = await fs.promises.stat(targetPath);
          console.log("✓ " + name + ": видео сохранено: " + targetPath);
          console.log("  Размер: " + (finalStats.size / 1024 / 1024).toFixed(2) + " MB");
          return { name, success: true, path: targetPath, size: finalStats.size };
        } catch (error) {
          const message = error.message || String(error);
          console.error("✗ " + name + ": " + message);
          return { name, success: false, error: message };
        } finally {
          if (obs) {
            try { await obs.disconnect(); } catch { /* Соединение могло закрыться ранее. */ }
          }
        }
      }),
    );

    console.log("\n========== ИТОГ СОХРАНЕНИЯ ВИДЕО ==========");
    for (const result of results) {
      if (result.success) console.log("✓ " + result.name + ": " + result.path);
      else console.error("✗ " + result.name + ": " + result.error);
    }
    const savedCount = results.filter((result) => result.success).length;
    const failedCount = results.length - savedCount;
    console.log("-------------------------------------------");
    console.log("Сохранено: " + savedCount + " из " + results.length);
    console.log("Ошибок: " + failedCount);
    console.log("===========================================\n");

    if (failedCount > 0) {
      throw new Error("Не удалось подтвердить сохранение видео для " + failedCount + " экземпляров OBS.");
    }
    return results;
  }

  async function disconnectAll() {
    const connectedInstances = [...instances];

    await Promise.allSettled(
      connectedInstances.map(async (instance) => {
        try {
          await instance.obs.disconnect();
          console.log(`Соединение с OBS ${instance.name} закрыто.`);
        } catch (error) {
          console.error(
            `Ошибка отключения OBS ${instance.name}: ${error.message}`,
          );
        }
      }),
    );

    instances.length = 0;
  }

  return {
    instances,
    launchAllInstances,
    prepareAllInstances,
    startAllRecordings,
    stopAllRecordings,
    disconnectAll,
  };
}

module.exports = createObsManager;
