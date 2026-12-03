const fs = require("fs");
const { setTimeout: delay } = require("timers/promises");

function createCheatManager(config, sandbox) {
  const cheats = config.cheats;

  async function validateCheat() {
    if (!cheats.enabled) {
      return;
    }

    if (!cheats.executable || !fs.existsSync(cheats.executable)) {
      throw new Error(`Файл чита не найден: ${cheats.executable}`);
    }

    console.log("Файл чита найден.");
  }

  async function launchCheat(boxName, index) {
    try {
      console.log(`Запускаем чит в ${boxName}...`);

      await sandbox.launchInSandbox(boxName, cheats.executable);

      console.log(`Чит для ${boxName} успешно запущен.`);

      return {
        boxName,
        success: true,
      };
    } catch (error) {
      console.error(`Ошибка запуска чита в ${boxName}:`, error.message);

      return {
        boxName,
        success: false,
        error: error.message,
      };
    }
  }

  async function launchAllCheats() {
    if (!cheats.enabled) {
      console.log("\nЗапуск читов отключён в конфигурации.");
      return [];
    }

    await validateCheat();

    const results = [];
    const launchDelay = cheats.launchDelay ?? 3000;

    console.log("\n=== ЗАПУСК ЧИТОВ ===");

    for (let index = 0; index < sandbox.sandboxNames.length; index++) {
      const boxName = sandbox.sandboxNames[index];

      const result = await launchCheat(boxName, index);

      results.push(result);

      if (index < sandbox.sandboxNames.length - 1) {
        await delay(launchDelay);
      }
    }

    const successful = results.filter((result) => result.success).length;

    console.log("\n=== РЕЗУЛЬТАТ ЗАПУСКА ЧИТОВ ===");
    console.log(`Успешно: ${successful}`);
    console.log(`Ошибки: ${results.length - successful}`);

    return results;
  }

  return {
    validateCheat,
    launchCheat,
    launchAllCheats,
  };
}

module.exports = createCheatManager;
