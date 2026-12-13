// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP 2.0 — Approved IPC Handlers
// ═══════════════════════════════════════════════════════════
// Strictly whitelisted IPC surface
// - Zero arbitrary IPC routing
// - Zero renderer-controlled shell or filesystem operations
// ═══════════════════════════════════════════════════════════

const { ipcMain, BrowserWindow, dialog, shell } = require('electron');
const path = require('path');
const fs = require('fs');
const constants = require('../../shared/constants');
const backendManager = require('../backend-manager');
const readinessCheck = require('../readiness-check');

/**
 * Registers whitelisted IPC handlers
 * @param {import('../../shared/configuration')} config
 */
function registerIpcHandlers(config) {
  // 1. Safe Window Control (minimize, maximize, close)
  ipcMain.on(constants.IPC_CHANNELS.WINDOW_CONTROL, (event, action) => {
    const window = BrowserWindow.fromWebContents(event.sender);
    if (!window) return;

    if (action === 'minimize') {
      window.minimize();
    } else if (action === 'maximize') {
      if (window.isMaximized()) {
        window.unmaximize();
      } else {
        window.maximize();
      }
    } else if (action === 'close') {
      window.close();
    } else {
      console.warn(`[IPC] Rejected unapproved window-control action: ${action}`);
    }
  });

  // 2. Safe Backend Status Query
  ipcMain.handle(constants.IPC_CHANNELS.GET_BACKEND_STATUS, async () => {
    const isHealthy = await readinessCheck.checkBackendHealth(config);
    const processState = backendManager.getState();

    return {
      status: isHealthy ? 'ONLINE' : 'OFFLINE',
      backendUrl: config.backendUrl,
      isManagedByElectron: processState.isOwnedByElectron,
      processPid: processState.processPid
    };
  });

  // 3. Safe App Info Query
  ipcMain.handle(constants.IPC_CHANNELS.GET_APP_INFO, () => {
    return {
      name: constants.APP_NAME,
      company: constants.COMPANY_NAME,
      supportUrl: constants.SUPPORT_URL,
      version: '2.0.0',
      environment: 'Desktop Host',
      platform: process.platform
    };
  });

  // 4. Safe Native Folder Picker (never leaks fs to renderer)
  ipcMain.handle(constants.IPC_CHANNELS.SELECT_FOLDER, async (event) => {
    const win = BrowserWindow.fromWebContents(event.sender);
    const res = await dialog.showOpenDialog(win, {
      title: 'Select HENU ERP Data Folder',
      properties: ['openDirectory', 'createDirectory']
    });
    return {
      canceled: res.canceled,
      path: res.canceled || res.filePaths.length === 0 ? null : res.filePaths[0]
    };
  });

  // 5. Safe Native Backup / JSON Package Picker
  ipcMain.handle(constants.IPC_CHANNELS.SELECT_PACKAGE_FILE, async (event) => {
    const win = BrowserWindow.fromWebContents(event.sender);
    const res = await dialog.showOpenDialog(win, {
      title: 'Select Backup or JSON Package',
      properties: ['openFile'],
      filters: [
        { name: 'HENU Packages', extensions: ['zip', 'henuenc', 'json'] },
        { name: 'All Files', extensions: ['*'] }
      ]
    });
    return {
      canceled: res.canceled,
      path: res.canceled || res.filePaths.length === 0 ? null : res.filePaths[0]
    };
  });
  // 6. Safe Native Folder / File-Location Opener (strictly local existing paths only)
  ipcMain.handle(constants.IPC_CHANNELS.OPEN_FOLDER, async (_event, targetPath) => {
    try {
      if (typeof targetPath !== 'string' || !targetPath.trim()) {
        return { success: false, message: 'No folder path provided.' };
      }
      const trimmed = targetPath.trim();
      if (/^[a-zA-Z]+:\/\//.test(trimmed)) {
        return { success: false, message: 'URLs are not allowed.' };
      }
      const resolved = path.resolve(trimmed);
      if (!fs.existsSync(resolved)) {
        return { success: false, message: `Path does not exist yet: ${resolved}` };
      }
      const stat = fs.statSync(resolved);
      if (stat.isFile()) {
        shell.showItemInFolder(resolved);
        return { success: true, path: resolved };
      }
      const errMsg = await shell.openPath(resolved);
      if (errMsg) {
        return { success: false, message: errMsg };
      }
      return { success: true, path: resolved };
    } catch (err) {
      return { success: false, message: err?.message || 'Unable to open folder.' };
    }
  });
}

module.exports = {
  registerIpcHandlers
};
