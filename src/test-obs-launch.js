const { spawn } = require("child_process");

const startExe = "C:\\Program Files\\Sandboxie-Plus\\Start.exe";

const obsExe = "C:\\Program Files\\obs-studio\\bin\\64bit\\obs64.exe";

console.log("Запускаем OBS напрямую через Start.exe...");

const child = spawn(startExe, ["/box:PvZ_1", "/wait", obsExe, "--multi"], {
  cwd: "C:\\Program Files\\obs-studio\\bin\\64bit",
  windowsHide: true,
  stdio: "inherit",
});

child.on("error", (error) => {
  console.error("Ошибка запуска Start.exe:", error.message);
});

child.on("exit", (code, signal) => {
  console.log("Start.exe завершился.");
  console.log("Код завершения:", code);
  console.log("Сигнал:", signal);
});
