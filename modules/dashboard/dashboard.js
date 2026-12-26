// ═══════════════════════════════════════════════════════════
// JEEVIKA ERP v2 — REAL-TIME EXECUTIVE DASHBOARD ENGINE
// Interactive Analytics, Canvas Spline, Sparklines & Quick Navigation
// ═══════════════════════════════════════════════════════════

const DashboardApp = (() => {
  let dashboardData = null;
  let activeTimeframe = 'ALL FY';
  let syncSecondsAgo = 0;
  let timerInterval = null;
  let autoRefreshInterval = null;

  function init() {
    setupTimeframeButtons();
    startSyncTimer();
    loadDashboard();

    // Auto-refresh data every 30 seconds
    if (autoRefreshInterval) clearInterval(autoRefreshInterval);
    autoRefreshInterval = setInterval(() => {
      loadDashboard(true);
    }, 30000);

    // Re-draw chart on window resize
    window.addEventListener('resize', () => {
      if (dashboardData) renderAnalyticsChart(dashboardData);
    });

    // Listen to parent society/FY switch events
    window.addEventListener('message', (e) => {
      if (e.data && (e.data.type === 'SOCIETY_CHANGED' || e.data.type === 'FY_CHANGED')) {
        loadDashboard(false);
      }
    });
  }

  function getActiveContext() {
    const socId = (window.Auth && typeof Auth.getSocietyId === 'function')
      ? Auth.getSocietyId()
      : parseInt(sessionStorage.getItem('activeSocietyId') || localStorage.getItem('activeSocietyId') || '1', 10);

    const fyId = (window.Auth && typeof Auth.getFYId === 'function')
      ? Auth.getFYId()
      : parseInt(sessionStorage.getItem('activeFYId') || localStorage.getItem('activeFYId') || '1', 10);

    const userName = (window.Auth && typeof Auth.getUserName === 'function')
      ? Auth.getUserName()
      : (sessionStorage.getItem('userName') || localStorage.getItem('userName') || 'ADMIN');

    const socName = (window.Auth && typeof Auth.getSocietyName === 'function')
      ? Auth.getSocietyName()
      : (sessionStorage.getItem('activeSocietyName') || localStorage.getItem('activeSocietyName') || 'JEEVIKA SOCIETY');

    return { socId, fyId, userName, socName };
  }

  function startSyncTimer() {
    if (timerInterval) clearInterval(timerInterval);
    syncSecondsAgo = 0;
    updateSyncBadge();
    timerInterval = setInterval(() => {
      syncSecondsAgo++;
      updateSyncBadge();
    }, 1000);
  }

  function updateSyncBadge() {
    const el = document.getElementById('syncTimerText');
    if (!el) return;
    if (syncSecondsAgo < 5) {
      el.textContent = 'Last updated just now';
    } else if (syncSecondsAgo < 60) {
      el.textContent = `Last updated ${syncSecondsAgo}s ago`;
    } else {
      const mins = Math.floor(syncSecondsAgo / 60);
      el.textContent = `Last updated ${mins}m ago`;
    }
  }

  function formatCurrency(val) {
    if (val === null || val === undefined || isNaN(val)) return '₹0';
    const num = Number(val);
    // Indian Currency formatting (e.g. 48,25,400)
    return '₹' + num.toLocaleString('en-IN', {
      maximumFractionDigits: 0,
      minimumFractionDigits: 0
    });
  }

  function formatShortCurrency(val) {
    if (!val || isNaN(val)) return '₹0';
    const num = Number(val);
    if (num >= 10000000) return '₹' + (num / 10000000).toFixed(1) + 'Cr';
    if (num >= 100000) return '₹' + (num / 100000).toFixed(1) + 'L';
    if (num >= 1000) return '₹' + (num / 1000).toFixed(0) + 'k';
    return '₹' + num.toLocaleString('en-IN');
  }

  function getGreeting() {
    const hour = new Date().getHours();
    if (hour < 12) return 'Good morning';
    if (hour < 17) return 'Good afternoon';
    return 'Good evening';
  }

  async function loadDashboard(isSilent = false) {
    const { socId, fyId, userName, socName } = getActiveContext();

    // Set Greeting Header
    const greetEl = document.getElementById('dashGreeting');
    if (greetEl) {
      greetEl.innerHTML = `${getGreeting()}, <strong>${escapeHtml(userName)}</strong>`;
    }

    const subEl = document.getElementById('dashSocietySub');
    if (subEl) {
      subEl.textContent = `Simple systems. Real progress. Here's what's happening with ${socName} today.`;
    }

    // Render Quick Notes reminder banner on dashboard
    if (window.QuickNotes && typeof QuickNotes.renderDashboardNotification === 'function') {
      QuickNotes.renderDashboardNotification(socId);
    }

    const refreshBtn = document.getElementById('btnRefresh');
    if (refreshBtn && !isSilent) refreshBtn.classList.add('spinning');

    try {
      let data = null;
      const fyCode = sessionStorage.getItem('activeFyCode') || sessionStorage.getItem('fyCode') || '';
      const fyParam = fyCode ? `&fyCode=${encodeURIComponent(fyCode)}` : '';
      if (window.API && typeof API.get === 'function') {
        const res = await API.get(`/dashboard/summary?societyId=${socId}&fyId=${fyId}${fyParam}`);
        if (res && res.success) data = res;
      } else {
        const apiBase = (window.APP_CONFIG && window.APP_CONFIG.API_BASE) || 'http://localhost:5002/api';
        const res = await fetch(`${apiBase}/dashboard/summary?societyId=${socId}&fyId=${fyId}${fyParam}`);
        if (res.ok) data = await res.json();
      }

      if (data) {
        dashboardData = data;
        syncSecondsAgo = 0;
        updateSyncBadge();
        renderKPIs(data);
        if (document.getElementById('analyticsCanvas')) renderAnalyticsChart(data);
        if (document.getElementById('pendingApprovalsList')) renderPendingApprovals(data);
        if (document.getElementById('recentActivityList')) renderRecentActivity(data);
      }
    } catch (err) {
      console.warn('Dashboard fetch error, rendering fallback data:', err);
      renderFallbackState(socName);
    } finally {
      if (refreshBtn) refreshBtn.classList.remove('spinning');
    }
  }

  function renderKPIs(data) {
    const kpi = data.kpis || {};
    const analytics = data.analytics || {};
    const billedSeries = Array.isArray(analytics.billed) && analytics.billed.length ? analytics.billed : [0, 0, 0, 0, 0, 0];
    const receivedSeries = Array.isArray(analytics.received) && analytics.received.length ? analytics.received : [0, 0, 0, 0, 0, 0];
    const totalBilled = Number(kpi.totalBilled ?? 0);
    const totalOutstanding = Number(kpi.totalOutstanding ?? 0);
    const overdueCount = Number(kpi.overdueCount ?? 0);
    const totalReceived = Number(kpi.totalReceived ?? 0);
    const collectionRate = Number(kpi.collectionRate ?? 0);
    const activeMembers = Number(kpi.activeMembers ?? kpi.totalMembers ?? 0);
    const bankAndCashBal = Number(kpi.bankAndCashBal ?? kpi.bankAndCashBalance ?? 0);
    const totalVouchers = Number(kpi.totalVouchers ?? (data.recentActivity ? data.recentActivity.length : 0));
    const pendingCount = Number(kpi.pendingActionsCount ?? overdueCount);

    // 1. Total Billing
    setText('valTotalSales', formatCurrency(totalBilled));
    if (data.fyLabel) setText('badgeSalesTrend', `FY ${data.fyLabel}`);
    renderSparkline('sparkSales', billedSeries, '#d97706');

    // 2. Outstanding Dues
    setText('valOutstanding', formatCurrency(totalOutstanding));
    setText('badgeOutstanding', `${overdueCount} OVERDUE`);
    renderSparkline('sparkOutstanding', billedSeries.map((b, i) => Math.max(0, b - (receivedSeries[i] || 0))), '#dc2626');

    // 3. Payments Received
    setText('valPaymentsReceived', formatCurrency(totalReceived));
    renderSparkline('sparkReceived', receivedSeries, '#0d9488');

    // 4. Collection Efficiency
    setText('valConversionRate', collectionRate.toFixed(1) + '%');
    setText('badgePending', `${pendingCount} PENDING`);
    renderSparkline('sparkConversion', billedSeries.map((b, i) => b > 0 ? Math.min(100, ((receivedSeries[i] || 0) / b) * 100) : 0), '#7c3aed');

    // 5. Active Members
    setText('valActiveClients', activeMembers);
    setText('badgeClients', `${activeMembers} active`);

    // 6. Bank & Cash Balance
    setText('valActiveServices', formatCurrency(bankAndCashBal));

    // 7. Posted Transactions
    setText('valProductsSold', totalVouchers);

    // 8. Pipeline Dues
    setText('valOrdersPipeline', pendingCount);
    setText('badgePipeline', formatShortCurrency(totalOutstanding) + ' value');
  }

  function renderSparkline(svgId, points, strokeColor) {
    const svg = document.getElementById(svgId);
    if (!svg) return;

    const width = 76;
    const height = 28;
    const max = Math.max(...points, 1);
    const min = Math.min(...points, 0);
    const range = max - min || 1;

    const coords = points.map((p, i) => {
      const x = (i / (points.length - 1)) * width;
      const y = height - ((p - min) / range) * (height - 6) - 3;
      return `${x.toFixed(1)},${y.toFixed(1)}`;
    });

    const pathData = 'M ' + coords.join(' L ');
    svg.innerHTML = `
      <path d="${pathData}" fill="none" stroke="${strokeColor}" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"/>
    `;
  }

  function setupTimeframeButtons() {
    const buttons = document.querySelectorAll('.time-pill-btn');
    buttons.forEach(btn => {
      btn.addEventListener('click', () => {
        buttons.forEach(b => b.classList.remove('active'));
        btn.classList.add('active');
        activeTimeframe = btn.dataset.timeframe;
        if (dashboardData) renderAnalyticsChart(dashboardData);
      });
    });
  }

  function renderAnalyticsChart(data) {
    const canvas = document.getElementById('analyticsCanvas');
    if (!canvas) return;

    const parentEl = canvas.parentElement;
    if (!parentEl) return;
    const rect = parentEl.getBoundingClientRect();
    if (rect.width <= 0) {
      requestAnimationFrame(() => {
        if (data && parentEl.getBoundingClientRect().width > 0) {
          renderAnalyticsChart(data);
        }
      });
      return;
    }

    const ctx = canvas.getContext('2d');
    const dpr = window.devicePixelRatio || 1;

    canvas.width = rect.width * dpr;
    canvas.height = rect.height * dpr;
    ctx.scale(dpr, dpr);

    const w = rect.width;
    const h = rect.height;

    // Use real analytics data from SQLite (or zeros if empty)
    let labels = Array.isArray(data.analytics?.labels) && data.analytics.labels.length
      ? data.analytics.labels
      : ["Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec", "Jan", "Feb", "Mar"];
    let billed = Array.isArray(data.analytics?.billed) && data.analytics.billed.length
      ? data.analytics.billed
      : new Array(labels.length).fill(0);
    let received = Array.isArray(data.analytics?.received) && data.analytics.received.length
      ? data.analytics.received
      : new Array(labels.length).fill(0);
    let expenses = Array.isArray(data.analytics?.expenses) && data.analytics.expenses.length
      ? data.analytics.expenses
      : new Array(labels.length).fill(0);

    if (activeTimeframe === '7D' && labels.length > 2) {
      labels = labels.slice(-2);
      billed = billed.slice(-2);
      received = received.slice(-2);
      expenses = expenses.slice(-2);
    } else if (activeTimeframe === '30D' && labels.length > 3) {
      labels = labels.slice(-3);
      billed = billed.slice(-3);
      received = received.slice(-3);
      expenses = expenses.slice(-3);
    } else if (activeTimeframe === '90D' && labels.length > 6) {
      labels = labels.slice(-6);
      billed = billed.slice(-6);
      received = received.slice(-6);
      expenses = expenses.slice(-6);
    }

    const padding = { top: 20, right: 30, bottom: 35, left: 60 };
    const chartW = w - padding.left - padding.right;
    const chartH = h - padding.top - padding.bottom;

    // Clear Canvas
    ctx.clearRect(0, 0, w, h);

    // Calculate Y Scale
    const allValues = [...billed, ...received, ...expenses];
    const maxVal = Math.max(...allValues, 10000) * 1.15;

    // Draw Grid Lines & Y-Axis Labels
    const gridRows = 4;
    ctx.strokeStyle = '#f1f5f9';
    ctx.lineWidth = 1;
    ctx.fillStyle = '#94a3b8';
    ctx.font = '10.5px Inter, sans-serif';
    ctx.textAlign = 'right';

    for (let i = 0; i <= gridRows; i++) {
      const y = padding.top + (chartH / gridRows) * i;
      const val = maxVal - (maxVal / gridRows) * i;

      ctx.beginPath();
      ctx.moveTo(padding.left, y);
      ctx.lineTo(w - padding.right, y);
      ctx.stroke();

      ctx.fillText(formatShortCurrency(val), padding.left - 10, y + 3.5);
    }

    // X-Axis Labels
    ctx.textAlign = 'center';
    const xStep = chartW / (labels.length - 1 || 1);
    labels.forEach((lbl, i) => {
      const x = padding.left + i * xStep;
      ctx.fillText(lbl, x, h - 10);
    });

    // Helper to get coordinates
    const getCoords = (dataArr) => {
      return dataArr.map((v, i) => {
        const x = padding.left + i * xStep;
        const y = padding.top + chartH - (v / maxVal) * chartH;
        return { x, y, val: v, label: labels[i] };
      });
    };

    const billedPts = getCoords(billed);
    const receivedPts = getCoords(received);
    const expensePts = getCoords(expenses);

    // 1. Draw Billed Gradient Area & Curve
    drawSmoothSpline(ctx, billedPts, '#5b46e5', true, 'rgba(91, 70, 229, 0.08)', padding.top + chartH);

    // 2. Draw Received Solid Curve
    drawSmoothSpline(ctx, receivedPts, '#10b981', false);

    // 3. Draw Expenses Dashed Curve
    ctx.save();
    ctx.setLineDash([4, 4]);
    drawSmoothSpline(ctx, expensePts, '#d97706', false);
    ctx.restore();

    // 4. Draw Interactive Dots on Billed
    billedPts.forEach(pt => {
      ctx.beginPath();
      ctx.arc(pt.x, pt.y, 4, 0, Math.PI * 2);
      ctx.fillStyle = '#ffffff';
      ctx.fill();
      ctx.lineWidth = 2.5;
      ctx.strokeStyle = '#5b46e5';
      ctx.stroke();
    });

    // Store points for mouse interaction
    canvas._chartPoints = { billedPts, receivedPts, expensePts };
    attachChartTooltip(canvas);
  }

  function drawSmoothSpline(ctx, points, strokeColor, isArea = false, fillStyle = '', bottomY = 0) {
    if (!points || points.length === 0) return;

    ctx.beginPath();
    ctx.moveTo(points[0].x, points[0].y);

    for (let i = 0; i < points.length - 1; i++) {
      const p0 = (i > 0) ? points[i - 1] : points[0];
      const p1 = points[i];
      const p2 = points[i + 1];
      const p3 = (i != points.length - 2) ? points[i + 2] : p2;

      const cp1x = p1.x + (p2.x - p0.x) / 6;
      const cp1y = p1.y + (p2.y - p0.y) / 6;
      const cp2x = p2.x - (p3.x - p1.x) / 6;
      const cp2y = p2.y - (p3.y - p1.y) / 6;

      ctx.bezierCurveTo(cp1x, cp1y, cp2x, cp2y, p2.x, p2.y);
    }

    if (isArea) {
      ctx.lineTo(points[points.length - 1].x, bottomY);
      ctx.lineTo(points[0].x, bottomY);
      ctx.closePath();
      ctx.fillStyle = fillStyle;
      ctx.fill();
    } else {
      ctx.strokeStyle = strokeColor;
      ctx.lineWidth = 2.5;
      ctx.stroke();
    }
  }

  function attachChartTooltip(canvas) {
    const tooltip = document.getElementById('chartTooltip');
    if (!tooltip) return;

    canvas.onmousemove = (e) => {
      const rect = canvas.getBoundingClientRect();
      const mouseX = e.clientX - rect.left;
      const pts = canvas._chartPoints?.billedPts;
      if (!pts || pts.length === 0) return;

      let closest = pts[0];
      let minDiff = Math.abs(mouseX - closest.x);
      let closestIdx = 0;

      pts.forEach((pt, i) => {
        const diff = Math.abs(mouseX - pt.x);
        if (diff < minDiff) {
          minDiff = diff;
          closest = pt;
          closestIdx = i;
        }
      });

      if (minDiff < 30) {
        const recVal = canvas._chartPoints.receivedPts[closestIdx]?.val || 0;
        const expVal = canvas._chartPoints.expensePts[closestIdx]?.val || 0;

        tooltip.innerHTML = `
          <strong>${closest.label}</strong><br/>
          <span style="color:#818cf8;">● Billed: ${formatCurrency(closest.val)}</span><br/>
          <span style="color:#34d399;">● Received: ${formatCurrency(recVal)}</span><br/>
          <span style="color:#fbbf24;">● Expenses: ${formatCurrency(expVal)}</span>
        `;
        tooltip.style.left = `${closest.x}px`;
        tooltip.style.top = `${closest.y - 12}px`;
        tooltip.classList.add('show');
      } else {
        tooltip.classList.remove('show');
      }
    };

    canvas.onmouseleave = () => {
      tooltip.classList.remove('show');
    };
  }

  function renderPendingApprovals(data) {
    const container = document.getElementById('pendingApprovalsList');
    if (!container) return;

    const list = data.pendingApprovals || [];
    const countBadge = document.getElementById('pendingApprovalsCount');
    if (countBadge) countBadge.textContent = `${list.length} PENDING`;

    if (list.length === 0) {
      container.innerHTML = `<div class="dash-empty-state"><i class="bi bi-check2-circle" style="font-size:20px; color:#10b981;"></i><br/>All member dues & bills settled!</div>`;
      return;
    }

    container.innerHTML = list.map(item => `
      <div class="dash-actionable-item">
        <div class="dai-left">
          <div class="dai-code-row">
            <span class="dai-code">${escapeHtml(item.billNo || 'MBIL-DUE')}</span>
            <span class="dash-kpi-badge ${item.daysOverdue > 30 ? 'danger' : 'purple'}">${escapeHtml(item.status || 'Pending')}</span>
          </div>
          <div class="dai-name" title="${escapeHtml(item.memberName || 'Member')}">
            ${escapeHtml(item.memberName || 'Member')} ${item.unit ? `(${escapeHtml(item.unit)})` : ''}
          </div>
          <div class="dai-meta">
            <span>${escapeHtml(item.billType || 'Maintenance')}</span>
            <span>•</span>
            <span class="${item.daysOverdue > 30 ? 'critical' : ''}">Overdue: ${item.daysOverdue || 0}d</span>
          </div>
        </div>
        <div class="dai-right">
          <div class="dai-amount">${formatCurrency(item.amount)}</div>
          <div class="d-flex gap-4">
            <button class="dai-btn" onclick="DashboardApp.openCollectReceipt('${item.memberCode || ''}', '${item.billNo || ''}', ${item.amount || 0})">
              Collect Receipt
            </button>
          </div>
        </div>
      </div>
    `).join('');
  }

  function renderRecentActivity(data) {
    const container = document.getElementById('recentActivityList');
    if (!container) return;

    const list = data.recentActivity || [];
    if (list.length === 0) {
      container.innerHTML = `<div class="dash-empty-state">No recent activity recorded.</div>`;
      return;
    }

    container.innerHTML = list.map(item => {
      const vType = (item.voucherType || '').toLowerCase();
      let iconClass = 'mrv';
      let icon = 'bi-receipt';
      let isCredit = true;

      if (vType.includes('pv') || vType.includes('pay')) {
        iconClass = 'pv';
        icon = 'bi-arrow-up-right';
        isCredit = false;
      } else if (vType.includes('jv') || vType.includes('journal')) {
        iconClass = 'jv';
        icon = 'bi-journal-bookmark';
      } else if (vType.includes('cv') || vType.includes('contra')) {
        iconClass = 'cv';
        icon = 'bi-arrow-left-right';
      } else if (vType.includes('mbil') || vType.includes('bill')) {
        iconClass = 'mbil';
        icon = 'bi-receipt-cutoff';
      }

      return `
        <div class="dash-activity-item" onclick="DashboardApp.openVoucherModule('${item.voucherType || 'JV'}')">
          <div class="activity-left">
            <div class="activity-icon ${iconClass}"><i class="bi ${icon}"></i></div>
            <div>
              <div class="activity-desc">${escapeHtml(item.description || item.voucherNo || 'Entry')}</div>
              <div class="activity-sub">${escapeHtml(item.voucherNo || '')} • ${escapeHtml(item.date || '')}</div>
            </div>
          </div>
          <div class="activity-right">
            <div class="activity-amount ${isCredit ? 'positive' : 'negative'}">
              ${isCredit ? '+' : '-'}${formatCurrency(item.amount)}
            </div>
          </div>
        </div>
      `;
    }).join('');
  }

  function renderFallbackState(socName) {
    const emptyState = {
      kpis: {
        totalBilled: 0,
        totalOutstanding: 0,
        totalReceived: 0,
        collectionRate: 0,
        overdueCount: 0,
        activeMembers: 0,
        bankAndCashBal: 0,
        totalVouchers: 0,
        pendingActionsCount: 0
      },
      analytics: {
        labels: ["Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec", "Jan", "Feb", "Mar"],
        billed: [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
        received: [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
        expenses: [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]
      },
      pendingApprovals: [],
      recentActivity: []
    };
    renderKPIs(emptyState);
    renderAnalyticsChart(emptyState);
    renderPendingApprovals(emptyState);
    renderRecentActivity(emptyState);
  }

  function openModule(moduleId, params = '') {
    if (window.WorkspaceManager && typeof window.WorkspaceManager.openModule === 'function') {
      window.WorkspaceManager.openModule(moduleId, params);
    } else if (parent && parent.WorkspaceManager && typeof parent.WorkspaceManager.openModule === 'function') {
      parent.WorkspaceManager.openModule(moduleId, params);
    } else {
      console.log('Navigate to:', moduleId, params);
    }
  }

  function openCollectReceipt(memberCode, billNo, amount) {
    openModule('member-receipt', `memCode=${encodeURIComponent(memberCode)}&billNo=${encodeURIComponent(billNo)}&amount=${amount}`);
  }

  function openVoucherModule(vType) {
    const t = (vType || '').toUpperCase();
    if (t.includes('MRV') || t.includes('RECEIPT')) openModule('member-receipt');
    else if (t.includes('PV') || t.includes('PAY')) openModule('payment-entry');
    else if (t.includes('CV') || t.includes('CONTRA')) openModule('contra-entry');
    else openModule('journal-voucher');
  }

  function setText(id, text) {
    const el = document.getElementById(id);
    if (el) el.textContent = text;
  }

  function escapeHtml(str) {
    if (!str) return '';
    return String(str).replace(/[&<>"']/g, m => ({
      '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#039;'
    })[m]);
  }

  return {
    init,
    loadDashboard,
    openModule,
    openCollectReceipt,
    openVoucherModule
  };
})();

if (typeof window !== 'undefined') {
  window.DashboardApp = DashboardApp;
}

document.addEventListener('DOMContentLoaded', () => {
  DashboardApp.init();
});
