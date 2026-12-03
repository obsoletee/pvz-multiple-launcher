const fs = require("fs");
const path = require("path");

const CONFIG_PATH = path.resolve(__dirname, "../config.json");

function loadConfig() {
  if (!fs.existsSync(CONFIG_PATH)) {
    throw new Error(
      "Файл config.json не найден. Создай его на основе config.example.json.",
    );
  }

  const config = JSON.parse(fs.readFileSync(CONFIG_PATH, "utf-8"));

  if (!config.sandboxie?.path) {
    throw new Error("Не указан путь к Sandboxie Plus.");
  }

  if (!config.game?.executable) {
    throw new Error("Не указан путь к EXE-файлу игры.");
  }

  if (!Number.isInteger(config.game.instances) || config.game.instances < 1) {
    throw new Error(
      "Количество экземпляров игры должно быть целым числом больше нуля.",
    );
  }

  if (config.obs?.enabled) {
    if (config.obs.batchSize !== undefined &&
        (!Number.isInteger(config.obs.batchSize) || config.obs.batchSize < 1)) {
      throw new Error("Размер пакета OBS (batchSize) должен быть целым числом больше нуля.");
    }

    if (!config.obs.executable) {
      throw new Error("Не указан путь к OBS Studio.");
    }

    if (!Number.isInteger(config.obs.basePort) || config.obs.basePort < 1) {
      throw new Error("Некорректный базовый порт OBS.");
    }

    if (config.obs.basePort + config.game.instances - 1 > 65535) {
      throw new Error("Диапазон портов OBS выходит за допустимые пределы.");
    }

    if (
      typeof config.obs.password !== "string" ||
      config.obs.password.length < 1
    ) {
      throw new Error("Не указан пароль WebSocket OBS.");
    }

    if (
      config.obs.launchDelay !== undefined &&
      (!Number.isInteger(config.obs.launchDelay) || config.obs.launchDelay < 0)
    ) {
      throw new Error(
        "Задержка запуска OBS должна быть неотрицательным числом.",
      );
    }
  }

  return config;
}

module.exports = loadConfig;
