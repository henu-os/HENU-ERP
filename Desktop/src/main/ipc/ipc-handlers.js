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

  // 7. Native A4 PDF Print Preview (renders exact A4 PDF in Chromium PDF viewer)
  ipcMain.handle(constants.IPC_CHANNELS.PREVIEW_A4_PDF, async (_event, payload) => {
    const os = require('os');
    let renderWin = null;
    try {
      const htmlContent = (payload && typeof payload.htmlContent === 'string') ? payload.htmlContent : '';
      const docTitle = (payload && typeof payload.title === 'string' && payload.title.trim()) ? payload.title.trim() : 'HENU ERP — A4 Print Preview';
      if (!htmlContent) return { success: false, message: 'No HTML content to preview.' };

      const tmpHtml = path.join(os.tmpdir(), `henu_preview_${Date.now()}.html`);
      const tmpPdf = path.join(os.tmpdir(), `henu_preview_${Date.now()}.pdf`);
      fs.writeFileSync(tmpHtml, htmlContent, 'utf8');

      renderWin = new BrowserWindow({
        show: false,
        width: 794,
        height: 1123,
        webPreferences: { offscreen: true, sandbox: true, contextIsolation: true }
      });
      await renderWin.loadFile(tmpHtml);
      const pdfBuf = await renderWin.webContents.printToPDF({
        pageSize: 'A4',
        landscape: false,
        printBackground: true,
        margins: { top: 0, bottom: 0, left: 0, right: 0 }
      });
      fs.writeFileSync(tmpPdf, pdfBuf);
      try { fs.unlinkSync(tmpHtml); } catch (_) {}
      renderWin.destroy();
      renderWin = null;

      const previewWin = new BrowserWindow({
        width: 960,
        height: 820,
        title: docTitle,
        autoHideMenuBar: true,
        webPreferences: { plugins: true, sandbox: true }
      });
      await previewWin.loadFile(tmpPdf);
      previewWin.on('closed', () => {
        try { fs.unlinkSync(tmpPdf); } catch (_) {}
      });
      return { success: true, pdfPath: tmpPdf };
    } catch (err) {
      if (renderWin && !renderWin.isDestroyed()) renderWin.destroy();
      return { success: false, message: err?.message || 'Unable to generate A4 PDF preview.' };
    }
  });
}

module.exports = {
  registerIpcHandlers
};
