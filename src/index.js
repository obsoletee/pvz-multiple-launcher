const loadConfig = require("./config");
const createSandboxManager = require("./sandbox");
const createGameManager = require("./game");
const createCheatManager = require("./cheats");
const createObsManager = require("./obs");

async function main() {
  try {
    console.log("=== PVZ MULTIPLE LAUNCHER ===\n");

    const config = loadConfig();

    const sandbox = createSandboxManager(config);
    const game = createGameManager(config, sandbox);
    const cheat = createCheatManager(config, sandbox);
    const obs = createObsManager(config, sandbox);

    console.log(`Количество экземпляров: ${config.game.instances}`);
    console.log(`Путь к игре: ${config.game.executable}`);

    await sandbox.createAllSandboxes();

    // Удаляем старые экземпляры OBS до запуска игры и читов.
    // Игра и читы при этом не должны затрагиваться.
    if (config.obs?.enabled) {
      await sandbox.stopObsInAllSandboxes();
    }

    await game.validateGame();
    await cheat.validateCheat();

    const gameResults = await game.launchAllInstances();

    const failedGames = gameResults.filter((result) => !result.success);

    if (failedGames.length > 0) {
      console.log("\nНе все экземпляры игры запустились.");
      console.log("Запуск читов и OBS пропущен.");
      return;
    }

    if (config.cheats.enabled) {
      const gameStartDelay = config.game.launchDelay ?? 2000;

      console.log(
        `\nОжидаем ${gameStartDelay / 1000} сек. перед запуском читов...`,
      );

      await new Promise((resolve) => setTimeout(resolve, gameStartDelay));

      await cheat.launchAllCheats();
    }

    if (config.obs?.enabled) {
      await obs.launchAllInstances();
    }

    console.log("\n=== РАБОТА ЗАВЕРШЕНА ===");
  } catch (error) {
    console.error("\nКРИТИЧЕСКАЯ ОШИБКА:", error.message);
    process.exitCode = 1;
  }
}

main();
