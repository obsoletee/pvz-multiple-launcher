const loadConfig = require("./config");
const createSandboxManager = require("./sandbox");
const createObsManager = require("./obs");

async function main() {
  try {
    console.log("=== PVZ MULTIPLE LAUNCHER: STOP ===\n");

    const config = loadConfig();

    const sandbox = createSandboxManager(config);
    const obs = createObsManager(config, sandbox);

    await obs.stopAllRecordings();

    console.log("\nРабота команды завершена.");
  } catch (error) {
    console.error("\nОШИБКА ОСТАНОВКИ ЗАПИСИ:", error.message || error);

    process.exitCode = 1;
  }
}

main();
