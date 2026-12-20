// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP 2.0 — Backend Lifecycle Manager
// ═══════════════════════════════════════════════════════════
// Strict Process Ownership Manager
// - Electron ONLY starts a backend if no backend is already active
// - Electron ONLY terminates the specific child process it started
// - NEVER terminates independently started backends (run.bat, IDE, CLI)
// - NEVER executes blanket port kills
// ═══════════════════════════════════════════════════════════

const { spawn, execSync } = require('child_process');
const fs = require('fs');
const path = require('path');
const os = require('os');

class BackendManager {
  constructor() {
    this.managedProcess = null;
    this.isOwnedByElectron = false;
    this.processPid = null;
    this.hasExited = false;
    this.lastExitCode = null;
    this.lastExitSignal = null;
    this.recentOutput = [];
    this.logStream = null;
  }

  _initLogStream() {
    try {
      const localAppData = process.env.LOCALAPPDATA || path.join(os.homedir(), 'AppData', 'Local');
      const logDir = path.join(localAppData, 'HENU_ERP', 'logs');
      fs.mkdirSync(logDir, { recursive: true });
      const logPath = path.join(logDir, 'backend.log');
      const prevLogPath = path.join(logDir, 'backend.log.1');
      if (fs.existsSync(logPath)) {
        try { fs.renameSync(logPath, prevLogPath); } catch (_) {}
      }
      this.logStream = fs.createWriteStream(logPath, { flags: 'a', encoding: 'utf8' });
      this._writeLog('INFO', `=== Backend log started at ${new Date().toISOString()} ===`);
    } catch (err) {
      console.error('[BackendManager] Failed to initialize backend.log:', err);
      this.logStream = null;
    }
  }

  _writeLog(level, message) {
    if (!this.logStream) return;
    try {
      this.logStream.write(`[${new Date().toISOString()}] [${level}] ${message}\n`);
    } catch (_) {}
  }

  _closeLogStream() {
    if (this.logStream) {
      try { this.logStream.end(); } catch (_) {}
      this.logStream = null;
    }
  }

  /**
   * Launch the local ASP.NET Core backend process
   * @param {import('../shared/configuration')} config
   * @returns {boolean} True if process spawn succeeded
   */
  startManagedBackend(config) {
    if (this.managedProcess && !this.hasExited) {
      console.log('[BackendManager] Managed backend process is already running (PID:', this.processPid, ')');
      return true;
    }

    console.log('[BackendManager] Spawning managed ASP.NET Core backend...');

    try {
      let command;
      let args;

      if (config.backendExe && fs.existsSync(config.backendExe)) {
        command = config.backendExe;
        args = [];
        console.log(`[BackendManager] Using standalone backend executable: ${command}`);
      } else if (config.backendDll && fs.existsSync(config.backendDll)) {
        command = 'dotnet';
        args = [config.backendDll];
        console.log(`[BackendManager] Using dotnet runtime DLL: ${config.backendDll}`);
      } else {
        command = 'dotnet';
        args = ['run', '--project', 'JeevikaERP.csproj'];
        console.log(`[BackendManager] Falling back to dotnet run in ${config.backendDir}`);
      }

      this._initLogStream();
      this._writeLog('INFO', `Spawning: ${command} ${args.join(' ')} (cwd=${config.backendDir}, webRoot=${config.rootDir})`);

      this.managedProcess = spawn(command, args, {
        cwd: config.backendDir,
        stdio: ['ignore', 'pipe', 'pipe'],
        windowsHide: true,
        env: {
          ...process.env,
          JEEVIKA_WEB_ROOT: config.rootDir,
          ASPNETCORE_ENVIRONMENT: config.isDevelopment ? 'Development' : 'Production'
        }
      });

      this.isOwnedByElectron = true;
      this.processPid = this.managedProcess.pid;
      this.hasExited = false;
      this.lastExitCode = null;
      this.lastExitSignal = null;
      this.recentOutput = [];

      console.log(`[BackendManager] Successfully spawned child backend (PID: ${this.processPid})`);
      this._writeLog('INFO', `Spawned child backend PID=${this.processPid}`);

      this.managedProcess.stdout.on('data', (data) => {
        const line = data.toString().trim();
        if (line) {
          console.log(`[Backend stdout] ${line}`);
          this._writeLog('STDOUT', line);
          this.recentOutput.push(line);
          if (this.recentOutput.length > 12) this.recentOutput.shift();
        }
      });

      this.managedProcess.stderr.on('data', (data) => {
        const line = data.toString().trim();
        if (line) {
          console.error(`[Backend stderr] ${line}`);
          this._writeLog('STDERR', line);
          this.recentOutput.push(`ERR: ${line}`);
          if (this.recentOutput.length > 12) this.recentOutput.shift();
        }
      });

      this.managedProcess.on('exit', (code, signal) => {
        console.log(`[BackendManager] Child backend (PID: ${this.processPid}) exited with code ${code}, signal ${signal}`);
        this._writeLog('EXIT', `Child backend PID=${this.processPid} exited with code=${code}, signal=${signal}`);
        this._closeLogStream();
        this.lastExitCode = code;
        this.lastExitSignal = signal;
        this.hasExited = true;
        this.managedProcess = null;
      });

      return true;
    } catch (err) {
      console.error('[BackendManager] Failed to spawn backend process:', err);
      this.managedProcess = null;
      this.isOwnedByElectron = false;
      this.processPid = null;
      return false;
    }
  }

  /**
   * Terminate the managed backend process if and only if Electron owns it
   */
  stopManagedBackend() {
    if (!this.isOwnedByElectron || !this.managedProcess || this.hasExited) {
      if (!this.isOwnedByElectron) {
        console.log('[BackendManager] Backend was started independently. Preserving independent process.');
      }
      return;
    }

    console.log(`[BackendManager] Terminating managed child backend process (PID: ${this.processPid})...`);

    try {
      if (process.platform === 'win32') {
        // Use taskkill only on the explicit PID tracked by this manager
        execSync(`taskkill /pid ${this.processPid} /T /F >nul 2>&1`);
      } else {
        this.managedProcess.kill('SIGTERM');
      }
    } catch (err) {
      // Process may already have terminated cleanly
    }

    this.managedProcess = null;
    this.isOwnedByElectron = false;
    this.hasExited = true;
    console.log('[BackendManager] Managed backend process cleanly terminated.');
  }

  /**
   * Get current ownership and process state
   */
  getState() {
    return {
      isOwnedByElectron: this.isOwnedByElectron,
      processPid: this.processPid,
      isRunning: this.managedProcess !== null && !this.hasExited,
      hasExited: this.hasExited,
      lastExitCode: this.lastExitCode,
      lastExitSignal: this.lastExitSignal
    };
  }

  getExitDiagnostic() {
    const tail = this.recentOutput.slice(-5).join(' | ');
    return `Backend process exited unexpectedly (code=${this.lastExitCode}, signal=${this.lastExitSignal}).${tail ? ' Details: ' + tail : ''}`;
  }
}

module.exports = new BackendManager();
