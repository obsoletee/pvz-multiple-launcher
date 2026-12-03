const { execFile } = require("child_process");
const { promisify } = require("util");
const fs = require("fs");
const os = require("os");
const net = require("net");
const path = require("path");

const execFileAsync = promisify(execFile);

function createSandboxManager(config) {
  const sandboxiePath = config.sandboxie.path;

  const sbieIni = path.join(sandboxiePath, "SbieIni.exe");
  const startExe = path.join(sandboxiePath, "Start.exe");

  const sandboxRoot = config.sandboxie.root || "C:\\Sandbox";
  const windowsUsername = os.userInfo().username;

  const systemDirectory = process.env.SystemRoot || "C:\\Windows";
  const taskkillExe = path.join(systemDirectory, "System32", "taskkill.exe");

  const sandboxNames = Array.from(
    { length: config.game.instances },
    (_, index) => `PvZ_${index + 1}`,
  );

  function delay(ms) {
    return new Promise((resolve) => setTimeout(resolve, ms));
  }

  async function waitForTcpPort(port, name, maxAttempts = 30) {
    for (let attempt = 1; attempt <= maxAttempts; attempt++) {
      const isOpen = await new Promise((resolve) => {
        const socket = net.createConnection({
          host: "127.0.0.1",
          port,
        });

        socket.setTimeout(1000);
        socket.once("connect", () => {
          socket.destroy();
          resolve(true);
        });
        socket.once("error", () => resolve(false));
        socket.once("timeout", () => {
          socket.destroy();
          resolve(false);
        });
      });

      if (isOpen) {
        console.log(`WebSocket ${name}: порт ${port} доступен.`);
        return;
      }

      if (attempt < maxAttempts) await delay(1000);
    }

    throw new Error(
      `OBS ${name} не открыл WebSocket-порт ${port} за ${maxAttempts} секунд. ` +
      "Проверьте конфигурацию obs-websocket и журнал OBS.",
    );
  }

  async function queryBoxes() {
    const { stdout } = await execFileAsync(sbieIni, ["query", "/boxes", "*"]);

    return stdout
      .split(/\\r?\\n/)
      .map((name) => name.trim())
      .filter(Boolean);
  }

  async function createSandbox(name) {
    const existingBoxes = await queryBoxes();

    if (existingBoxes.includes(name)) {
      console.log(`Песочница ${name} уже существует.`);
      return;
    }

    console.log(`Создаём песочницу ${name}...`);

    await execFileAsync(sbieIni, ["set", name, "Enabled", "y"]);

    const updatedBoxes = await queryBoxes();

    if (!updatedBoxes.includes(name)) {
      throw new Error(`Не удалось создать песочницу ${name}.`);
    }

    console.log(`Песочница ${name} успешно создана.`);
  }

  function getSandboxedPath(name, hostPath) {
    const normalizedPath = path.win32.normalize(hostPath);
    const match = normalizedPath.match(/^([a-z]):\\(.*)$/i);
    if (!match) return null;
    return path.join(
      sandboxRoot,
      windowsUsername,
      name,
      "drive",
      match[1].toUpperCase(),
      match[2],
    );
  }

  function getRecordingDirectory(name) {
    return path.resolve(
      process.cwd(),
      config.obs.recordingPath || "./rec",
      name,
    );
  }

  function normalizeWindowsPath(value) {
    return value
      .trim()
      .replace(/^OpenFilePath\\s*=/i, "")
      .replace(/^["']|["']$/g, "")
      .replace(/\\//g, "\\\\")
      .replace(/\\\\+$/, "")
      .toLowerCase();
  }

  async function configureRecordingAccess(name) {
    const recordingDirectory = getRecordingDirectory(name);

    await fs.promises.mkdir(recordingDirectory, {
      recursive: true,
    });

    const accessRule = `obs64.exe,${recordingDirectory}\\\\`;

    console.log(`Проверяем доступ OBS к папке ${name}...`);

    const { stdout } = await execFileAsync(sbieIni, [
      "query",
      name,
      "OpenFilePath",
    ]);

    const normalizedRule = normalizeWindowsPath(accessRule);

    const existingRules = stdout
      .split(/\\r?\\n/)
      .map(normalizeWindowsPath)
      .filter(Boolean);

    if (existingRules.includes(normalizedRule)) {
      console.log(`Правило доступа для ${name} уже существует.`);
      return false;
    }

    await execFileAsync(sbieIni, ["append", name, "OpenFilePath", accessRule]);

    console.log(`Правило прямого доступа добавлено для ${name}:`);
    console.log(recordingDirectory);

    return true;
  }

  async function createAllSandboxes() {
    let recordingRulesChanged = false;

    for (const name of sandboxNames) {
      await createSandbox(name);

      if (config.obs?.enabled) {
        const changed = await configureRecordingAccess(name);

        if (changed) {
          recordingRulesChanged = true;
        }
      }
    }

    if (recordingRulesChanged) {
      console.log("\\nПрименяем настройки Sandboxie...");

      await execFileAsync(startExe, ["/reload"]);

      console.log("Команда перезагрузки конфигурации отправлена.");
    }

    console.log("\\nВсе песочницы проверены.");
  }

  async function stopObsInSandbox(name) {
    console.log(`\\nПроверяем старые процессы OBS в ${name}...`);

    try {
      await execFileAsync(
        startExe,
        [`/box:${name}`, taskkillExe, "/F", "/IM", "obs64.exe"],
        {
          windowsHide: true,
        },
      );

      console.log(`Старые процессы OBS в ${name} завершены.`);
    } catch (error) {
      if (error.code === 128) {
        console.log(`В ${name} старые процессы OBS не найдены.`);
        return;
      }

      throw new Error(
        `Не удалось завершить OBS в ${name}: ${
          error.stderr || error.message || error
        }`,
      );
    }

    await delay(1000);
  }

  async function stopObsInAllSandboxes() {
    console.log("\\n=== ЗАВЕРШЕНИЕ ПРЕДЫДУЩИХ ПРОЦЕССОВ OBS ===");

    for (const name of sandboxNames) {
      await stopObsInSandbox(name);
    }

    console.log("\\nОчистка OBS завершена.");
  }

  async function launchInSandbox(name, executable) {
    const boxes = await queryBoxes();

    if (!boxes.includes(name)) {
      throw new Error(`Песочница ${name} не найдена.`);
    }

    const gamePath = path.resolve(executable);
    const gameDirectory = path.dirname(gamePath);

    await execFileAsync(startExe, [`/box:${name}`, gamePath], {
      cwd: gameDirectory,
    });
  }

  function getObsConfigPath(name) {
    return path.join(
      sandboxRoot,
      windowsUsername,
      name,
      "user",
      "current",
      "AppData",
      "Roaming",
      "obs-studio",
      "plugin_config",
      "obs-websocket",
      "config.json",
    );
  }

  async function configureObsWebSocket(name, port, password) {
    const configPath = getObsConfigPath(name);
    const configDirectory = path.dirname(configPath);

    await fs.promises.mkdir(configDirectory, { recursive: true });

    const obsConfig = {
      alerts_enabled: false,
      auth_required: true,
      first_load: false,
      server_enabled: true,
      server_password: password,
      server_port: port,
    };

    await fs.promises.writeFile(
      configPath,
      JSON.stringify(obsConfig, null, 2),
      "utf-8",
    );

    const savedConfig = JSON.parse(
      await fs.promises.readFile(configPath, "utf-8"),
    );

    if (
      savedConfig.server_enabled !== true ||
      savedConfig.server_port !== port ||
      savedConfig.server_password !== password
    ) {
      throw new Error(
        `Не удалось проверить конфигурацию WebSocket для ${name}.`,
      );
    }

    console.log(`WebSocket настроен для ${name}: порт ${port}.`);
  }

  async function startObsProcess(name, obsPath, obsDirectory) {
    await execFileAsync(startExe, [`/box:${name}`, obsPath, "--multi"], {
      cwd: obsDirectory,
      windowsHide: true,
    });
  }

  async function launchObsInSandbox(name, executable, port, password) {
    const boxes = await queryBoxes();

    if (!boxes.includes(name)) {
      throw new Error(`Песочница ${name} не найдена.`);
    }

    const obsPath = path.resolve(executable);
    const obsDirectory = path.dirname(obsPath);

    if (!fs.existsSync(obsPath)) {
      throw new Error(`OBS не найден: ${obsPath}`);
    }

    // Первый запуск может создать профиль OBS и перезаписать заранее
    // подготовленный конфиг obs-websocket значениями по умолчанию.
    await configureObsWebSocket(name, port, password);

    console.log(`Запускаем OBS для первичной инициализации в ${name}...`);
    await startObsProcess(name, obsPath, obsDirectory);
    await delay(3000);

    // После первичной инициализации повторно применяем конфиг и
    // перезапускаем OBS, чтобы WebSocket гарантированно прочитал его.
    await configureObsWebSocket(name, port, password);
    await stopObsInSandbox(name);

    console.log(`Запускаем OBS ${name} с проверенной конфигурацией...`);
    await startObsProcess(name, obsPath, obsDirectory);
    await waitForTcpPort(port, name);

    console.log(`OBS ${name} запущен, WebSocket доступен на порту ${port}.`);
  }

  return {
    sandboxNames,
    getSandboxedPath,
    queryBoxes,
    createSandbox,
    createAllSandboxes,
    stopObsInSandbox,
    stopObsInAllSandboxes,
    launchInSandbox,
    launchObsInSandbox,
  };
}

module.exports = createSandboxManager;
