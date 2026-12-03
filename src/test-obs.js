const { OBSWebSocket } = require("obs-websocket-js");

const obs = new OBSWebSocket();

async function main() {
  try {
    console.log("Подключаемся к OBS...");

    const connection = await obs.connect(
      "ws://127.0.0.1:4455",
      "change-this-password_1",
    );

    console.log("\nУспешное подключение к OBS!");

    const version = await obs.call("GetVersion");

    console.log("\nИнформация об OBS:");
    console.log(`Версия OBS: ${version.obsVersion}`);
    console.log(`Версия WebSocket: ${version.obsWebSocketVersion}`);
    console.log(`Платформа: ${version.platformDescription}`);

    const stats = await obs.call("GetStats");

    console.log("\nСтатистика OBS:");
    console.log(`FPS: ${stats.activeFps}`);
    console.log(`Загрузка CPU: ${stats.cpuUsage.toFixed(2)}%`);
  } catch (error) {
    console.error("\nОшибка подключения или выполнения команды:");
    console.error(error.message);
    process.exitCode = 1;
  } finally {
    try {
      await obs.disconnect();
    } catch {
      // Соединение могло не установиться.
    }
  }
}

main();
