const fs = require("fs");
const { setTimeout: delay } = require("timers/promises");

function createGameManager(config, sandbox) {
  const executable = config.game.executable;
  const launchDelay = config.game.launchDelay ?? 2000;

  async function validateGame() {
    if (!fs.existsSync(executable)) {
      throw new Error(`Файл игры не найден: ${executable}`);
    }

    console.log("Файл игры найден.");
  }

  async function launchInstance(boxName, index) {
    try {
      console.log(
        `\n[${index + 1}/${config.game.instances}] Запускаем игру в ${boxName}...`,
      );

      await sandbox.launchInSandbox(boxName, executable);

      console.log(
        `[${index + 1}/${config.game.instances}] Команда запуска отправлена успешно.`,
      );

      return {
        boxName,
        success: true,
      };
    } catch (error) {
      console.error(
        `[${index + 1}/${config.game.instances}] Ошибка запуска ${boxName}:`,
        error.message,
      );

      return {
        boxName,
        success: false,
        error: error.message,
      };
    }
  }

  async function launchAllInstances() {
    await validateGame();

    const results = [];

    console.log("\n=== ЗАПУСК ИГРЫ ===");

    for (let index = 0; index < sandbox.sandboxNames.length; index++) {
      const boxName = sandbox.sandboxNames[index];

      const result = await launchInstance(boxName, index);

      results.push(result);

      if (index < sandbox.sandboxNames.length - 1) {
        console.log(`Ожидаем ${launchDelay / 1000} сек...`);
        await delay(launchDelay);
      }
    }

    const successful = results.filter((result) => result.success).length;

    const failed = results.length - successful;

    console.log("\n=== РЕЗУЛЬТАТ ЗАПУСКА ===");
    console.log(`Успешно: ${successful}`);
    console.log(`Ошибки: ${failed}`);

    return results;
  }

  return {
    validateGame,
    launchInstance,
    launchAllInstances,
  };
}

module.exports = createGameManager;
