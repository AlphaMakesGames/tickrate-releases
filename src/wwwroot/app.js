const app = {
  currentView: 'projectsView',
  status: null,
  gamification: null,
  leaderboard: null,
  leaderboardScope: 'everyone', // 'friends' | 'everyone'
  leaderboardTab: 'weekly',     // 'weekly' | 'monthly' | 'alltime'
  globalAnalyticsData: null,
  globalActivityRange: 'monthly', // 'monthly' | 'weekly' | 'daily'
  currentPublicProfile: null,
  viewingFriendCode: 'self',
  projects: [],
  filteredProjects: [],
  creativeApps: [],
  expandedCreativeApps: {},
  bundleMode: 'new',
  currentProject: null,
  rules: [],
  settings: {},
  projectFilter: 'all',
  projectSearchQuery: '',
  projectSortBy: 'lastWorked',
  theme: 'dark',

  doughnutChart: null,
  hourlyChart: null,
  monthlyChart: null,

  statusPollTimer: null,
  liveTickerTimer: null,
  updatePollTimer: null,
  updateStatus: null,
  dismissedUpdateVersion: null,
  liveSessionSeconds: 0,

  getCssVar(name, fallback) {
    return getComputedStyle(document.documentElement).getPropertyValue(name).trim() || fallback;
  },

  getCategoryColor(category) {
    const map = {
      GameEditor: this.getCssVar('--cat-unity', '#6e9ec2'),
      UnityEditor: this.getCssVar('--cat-unity', '#6e9ec2'),
      CodeIDE: this.getCssVar('--cat-code', '#6ea884'),
      Art3D: this.getCssVar('--cat-art', '#9b86b8'),
      Audio: this.getCssVar('--cat-audio', '#c9726b'),
      ResearchDocs: this.getCssVar('--cat-research', '#d4a64a'),
      Ignored: this.getCssVar('--ink-muted', '#6f6b63')
    };
    return map[category] || this.getCssVar('--ink-muted', '#6f6b63');
  },

  getEngineDotColor(p) {
    if (p.unityVersion === 'Custom Bundle' || p.engineName === 'Custom Bundle') {
      return this.getCssVar('--cat-research', '#d4a64a');
    }
    const raw = (p.engineName || 'Unity').toLowerCase();
    if (raw === 'unreal') return this.getCssVar('--cat-art', '#9b86b8');
    if (raw === 'godot') return this.getCssVar('--cat-unity', '#6e9ec2');
    if (raw === 'gamemaker') return this.getCssVar('--accent', '#de9259');
    return this.getCssVar('--cat-code', '#6ea884');
  },

  getEngineMetaText(p) {
    if (p.unityVersion === 'Custom Bundle' || p.engineName === 'Custom Bundle') {
      return 'Custom bundle';
    }
    const raw = (p.engineName || 'Unity');
    return p.unityVersion ? `${raw} ${p.unityVersion}` : raw;
  },

  getDisciplineColor(discipline) {
    if (discipline === 'Audio') return this.getCssVar('--cat-audio', '#c9726b');
    if (discipline === '2D / Pixel Art') return this.getCssVar('--cat-unity', '#6e9ec2');
    if (discipline === 'Code / IDE') return this.getCssVar('--cat-code', '#6ea884');
    return this.getCssVar('--cat-art', '#9b86b8');
  },

  initTheme() {
    let saved = 'dark';
    try {
      saved = localStorage.getItem('tickrate-theme') === 'light' ? 'light' : 'dark';
    } catch { }
    this.setTheme(saved, false);
  },

  toggleTheme() {
    this.setTheme(this.theme === 'dark' ? 'light' : 'dark', true);
  },

  setTheme(mode, redrawCharts = true) {
    this.theme = mode === 'light' ? 'light' : 'dark';
    document.documentElement.classList.toggle('dark', this.theme === 'dark');
    try {
      localStorage.setItem('tickrate-theme', this.theme);
    } catch { }

    const themeMeta = document.querySelector('meta[name="theme-color"]');
    if (themeMeta) {
      themeMeta.setAttribute('content', this.theme === 'dark' ? '#111110' : '#f7f5f0');
    }

    const iconEl = document.getElementById('themeToggleIcon');
    if (iconEl) {
      iconEl.innerHTML = this.theme === 'dark'
        ? '<svg viewBox="0 0 24 24" width="14" height="14" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="4"/><path d="M12 2v2"/><path d="M12 20v2"/><path d="m4.93 4.93 1.41 1.41"/><path d="m17.66 17.66 1.41 1.41"/><path d="M2 12h2"/><path d="M20 12h2"/><path d="m6.34 17.66-1.41 1.41"/><path d="m19.07 4.93-1.41 1.41"/></svg>'
        : '<svg viewBox="0 0 24 24" width="14" height="14" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M12 3a6 6 0 0 0 9 9 9 9 0 1 1-9-9Z"/></svg>';
    }

    document.querySelectorAll('#settingsThemeToggle .seg-btn').forEach(btn => {
      btn.classList.toggle('active', btn.dataset.theme === this.theme);
    });

    if (redrawCharts) {
      if (this.currentView === 'projectAnalyticsView' && this.currentProject) {
        this.renderProjectAnalytics();
      } else if (this.currentView === 'globalStatsView' && this.globalAnalyticsData) {
        this.renderGlobalStats(this.globalAnalyticsData);
      } else if (this.currentView === 'projectsView') {
        this.renderProjectsGrid();
        this.renderCreativeStudio();
      } else if (this.currentView === 'publicProfileView' && this.currentPublicProfile) {
        this.renderPublicProfile();
      }
    }
  },

  init() {
    this.initTheme();
    this.pollStatus();
    this.loadGamification();
    this.statusPollTimer = setInterval(() => this.pollStatus(), 3000);
    this.liveTickerTimer = setInterval(() => this.tickLiveCounter(), 1000);
    setInterval(() => {
      this.loadGamification();
      if (this.currentView === 'projectsView') {
        this.loadProjects();
      } else if (this.currentView === 'friendsView') {
        this.loadLeaderboard(false);
      }
    }, 15000);

    this.loadProjects();
    this.loadSettings();
    this.loadUpdateStatus();
    setInterval(() => this.loadUpdateStatus(), 60000);

    document.addEventListener('click', (e) => {
      const pauseBtn = document.getElementById('pauseResumeBtn');
      const pauseDropdown = document.getElementById('pauseDropdown');
      if (pauseDropdown && pauseBtn && !pauseBtn.contains(e.target) && !pauseDropdown.contains(e.target)) {
        pauseDropdown.style.display = 'none';
      }

      if (!e.target.closest('.card-menu-wrap')) {
        this.closeAllProjectMenus();
      }
    });

    document.addEventListener('keydown', (e) => {
      if (e.key === 'Escape') {
        ['trimModal', 'renameModal', 'mergeModal', 'addRuleModal', 'bundleModal', 'confirmModal'].forEach(id => {
          const el = document.getElementById(id);
          if (el && el.style.display !== 'none') {
            this.closeModal(id);
          }
        });
      }
    });

    const pauseBtn = document.getElementById('pauseResumeBtn');
    if (pauseBtn) {
      pauseBtn.addEventListener('click', (e) => {
        e.stopPropagation();
        this.handlePauseResumeClick();
      });
    }
  },

  focusSearch() {
    if (this.currentView !== 'projectsView') {
      this.switchView('projectsView');
    }
    setTimeout(() => {
      document.getElementById('projectSearchInput')?.focus();
    }, 40);
  },

  async pollStatus() {
    try {
      const res = await fetch('/api/status', { cache: 'no-store' });
      if (!res.ok) return;
      const data = await res.json();
      this.status = data;
      this.liveSessionSeconds = data.sessionDurationSeconds;
      this.renderStatusPill();
    } catch { }
  },

  tickLiveCounter() {
    if (this.status && this.status.isTracking && !this.status.isPaused) {
      this.liveSessionSeconds += 1;
      this.renderLiveTickerText();
    }
  },

  renderStatusPill() {
    const dot = document.getElementById('liveStatusDot');
    const mobileDot = document.getElementById('mobileStatusDot');
    const headline = document.getElementById('liveStatusHeadline');
    const subline = document.getElementById('liveStatusSubline');
    const pauseBtnIcon = document.getElementById('pauseResumeIcon');
    const todayMeta = document.getElementById('projectsTodayMeta');

    if (!this.status) return;

    const pauseSvg = '<svg viewBox="0 0 24 24" width="12" height="12" fill="currentColor"><path d="M6 19h4V5H6v14zm8-14v14h4V5h-4z"/></svg>';
    const playSvg = '<svg viewBox="0 0 24 24" width="12" height="12" fill="currentColor"><path d="M8 5v14l11-7z"/></svg>';

    let dotClass = 'status-dot';
    if (this.status.isPaused) {
      dotClass = 'status-dot paused';
      headline.textContent = this.status.pauseRemainingSeconds > 0
        ? `Paused (${Math.ceil(this.status.pauseRemainingSeconds / 60)}m)`
        : 'Paused';
      subline.textContent = '';
      pauseBtnIcon.innerHTML = playSvg;
    } else if (this.status.isTracking && this.status.trackingTier === 1 && this.status.activeProject) {
      dotClass = 'status-dot tracking';
      headline.textContent = this.status.activeProject.displayName;
      this.renderLiveTickerText();
      pauseBtnIcon.innerHTML = pauseSvg;
    } else if (this.status.isTracking && this.status.trackingTier === 2 && this.status.standaloneAppName) {
      dotClass = 'status-dot tracking';
      headline.textContent = this.status.standaloneAppName;
      this.renderLiveTickerText();
      pauseBtnIcon.innerHTML = pauseSvg;
    } else if (this.status.standaloneAppName && this.status.liveStatusText && this.status.liveStatusText !== 'Idle') {
      dotClass = 'status-dot tracking';
      headline.textContent = this.status.standaloneAppName;
      const fileLabel = this.status.detailLabel || 'Untitled';
      subline.textContent = `· ${fileLabel} · ${this.formatDurationHms(this.liveSessionSeconds)}`;
      pauseBtnIcon.innerHTML = pauseSvg;
    } else {
      headline.textContent = 'Idle';
      subline.textContent = '';
      pauseBtnIcon.innerHTML = pauseSvg;
    }

    if (dot) dot.className = dotClass;
    if (mobileDot) mobileDot.className = dotClass;

    if (todayMeta) {
      const todayFormatted = this.formatHoursMinutes(this.status.todayActiveSeconds || 0);
      todayMeta.textContent = `${todayFormatted} tracked today`;
    }
  },

  renderLiveTickerText() {
    if (!this.status || !this.status.isTracking) return;
    const subline = document.getElementById('liveStatusSubline');
    const durationFormatted = this.formatDurationHms(this.liveSessionSeconds);

    if (this.status.trackingTier === 1 && this.status.activeProject) {
      const fallbackProc = this.status.activeProject.engineName || 'Engine';
      const appName = (this.status.currentProcess || fallbackProc).replace(/\.exe$/i, '');
      subline.textContent = `· ${appName} · ${durationFormatted}`;
    } else if (this.status.trackingTier === 2 && this.status.standaloneAppName) {
      const fileLabel = this.status.detailLabel || 'Untitled';
      subline.textContent = `· ${fileLabel} · ${durationFormatted}`;
    }
  },

  handlePauseResumeClick() {
    if (!this.status) return;
    if (this.status.isPaused) {
      this.resumeTracking();
    } else {
      const dropdown = document.getElementById('pauseDropdown');
      dropdown.style.display = dropdown.style.display === 'none' ? 'flex' : 'none';
    }
  },

  async pauseTracking(minutes) {
    document.getElementById('pauseDropdown').style.display = 'none';
    try {
      const res = await fetch('/api/tracking/pause', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ durationMinutes: minutes > 0 ? minutes : null })
      });
      if (res.ok) {
        this.status = await res.json();
        this.renderStatusPill();
        this.showToast(minutes > 0 ? `Paused for ${minutes}m` : 'Tracking paused', 'info');
      }
    } catch {
      this.showToast('Failed to pause tracking', 'error');
    }
  },

  async resumeTracking() {
    try {
      const res = await fetch('/api/tracking/resume', { method: 'POST' });
      if (res.ok) {
        this.status = await res.json();
        this.renderStatusPill();
        this.showToast('Tracking resumed', 'success');
      }
    } catch {
      this.showToast('Failed to resume tracking', 'error');
    }
  },

  switchView(viewId) {
    this.currentView = viewId;

    document.querySelectorAll('.top-icon-btn, .mob-nav-btn').forEach(btn => {
      btn.classList.toggle('active', btn.dataset.view === viewId);
    });

    document.querySelectorAll('.view-panel').forEach(panel => {
      panel.classList.toggle('active', panel.id === viewId);
    });

    window.scrollTo(0, 0);

    if (viewId === 'projectsView') {
      this.loadProjects();
    } else if (viewId === 'friendsView') {
      this.loadLeaderboard(true);
    } else if (viewId === 'globalStatsView') {
      this.loadGlobalStats();
    } else if (viewId === 'appRulesView') {
      this.loadRules();
    } else if (viewId === 'settingsView') {
      this.loadSettings();
      this.loadUpdateStatus();
    }
  },

  async loadProjects() {
    try {
      const [projRes, creativeRes] = await Promise.all([
        fetch('/api/projects', { cache: 'no-store' }),
        fetch('/api/creative-studio', { cache: 'no-store' })
      ]);

      if (projRes.ok) {
        this.projects = await projRes.json();
        this.filterProjects();
      }
      if (creativeRes.ok) {
        this.creativeApps = await creativeRes.json();
        this.renderCreativeStudio();
      }
    } catch {
      this.showToast('Failed to load projects', 'error');
    }
  },

  refreshProjects() {
    this.loadProjects();
    this.showToast('Refreshed', 'info');
  },

  setProjectFilter(filter) {
    this.projectFilter = filter;
    document.querySelectorAll('#projectsView .u-tab').forEach(btn => {
      if (btn.dataset.filter) {
        btn.classList.toggle('active', btn.dataset.filter === filter);
      }
    });
    this.filterProjects();
  },

  filterProjects() {
    const input = document.getElementById('projectSearchInput');
    const search = input ? input.value.trim().toLowerCase() : '';
    this.projectSearchQuery = search;

    this.filteredProjects = this.projects.filter(p => {
      if (this.projectFilter === 'pinned' && !p.isPinned) return false;
      if (this.projectFilter === 'archived' && !p.isArchived) return false;
      if (this.projectFilter === 'active' && p.isArchived) return false;
      if (this.projectFilter === 'all' && p.isArchived) return false;

      if (search) {
        return p.displayName.toLowerCase().includes(search) || p.folderPath.toLowerCase().includes(search);
      }
      return true;
    });

    this.sortProjects();
    this.renderCreativeStudio();
  },

  sortProjects() {
    const sortBy = document.getElementById('projectSortSelect')?.value || 'lastWorked';
    this.projectSortBy = sortBy;

    this.filteredProjects.sort((a, b) => {
      if (this.projectFilter !== 'archived') {
        if (a.isPinned && !b.isPinned) return -1;
        if (!a.isPinned && b.isPinned) return 1;
      }

      if (sortBy === 'lastWorked') return new Date(b.lastWorkedAt) - new Date(a.lastWorkedAt);
      if (sortBy === 'mostTime') return b.totalActiveSeconds - a.totalActiveSeconds;
      if (sortBy === 'name') return a.displayName.localeCompare(b.displayName);
      if (sortBy === 'created') return new Date(b.createdAt) - new Date(a.createdAt);
      return 0;
    });

    this.renderProjectsGrid();
  },

  renderProjectsGrid() {
    const grid = document.getElementById('projectsGrid');
    const countEl = document.getElementById('gameProjectsCount');
    if (countEl) countEl.textContent = `${this.filteredProjects.length}`;

    if (this.filteredProjects.length === 0) {
      const emptyMsg = this.projects.length === 0
        ? 'No game projects yet — open Unity, Unreal, Godot, or GameMaker to track automatically.'
        : 'No projects match your current filter.';
      grid.innerHTML = `<div class="empty-row">${emptyMsg}</div>`;
      return;
    }

    grid.innerHTML = this.filteredProjects.map(p => this.createProjectRowHtml(p)).join('');
  },

  createProjectRowHtml(p) {
    const totalHours = this.formatHoursMinutes(p.totalActiveSeconds);
    const lastWorkedText = this.formatRelativeTime(p.lastWorkedAt);
    const dotColor = this.getEngineDotColor(p);
    const engineMeta = this.getEngineMetaText(p);

    const total = p.totalActiveSeconds;
    const slices = [
      { name: 'Game Editor', sec: p.unityEditorSeconds, cls: 'slice-unity' },
      { name: 'Code / IDE', sec: p.codeIdeSeconds, cls: 'slice-code' },
      { name: 'Art / 3D', sec: p.art3DSeconds, cls: 'slice-art' },
      { name: 'Audio', sec: p.audioSeconds, cls: 'slice-audio' },
      { name: 'Research / Docs', sec: p.researchDocsSeconds, cls: 'slice-research' }
    ];

    const progressBarHtml = total > 0
      ? slices.map(s => {
          const pct = Math.round((s.sec / total) * 1000) / 10;
          if (pct <= 0) return '';
          return `<div class="stacked-slice ${s.cls}" style="width: ${pct}%;" title="${s.name}: ${this.formatHoursMinutes(s.sec)} (${pct}%)"></div>`;
        }).join('')
      : '';

    const sessionLabel = `${p.sessionCount} session${p.sessionCount === 1 ? '' : 's'}`;

    return `
      <div class="project-row" onclick="app.openProjectAnalytics(${p.id})">
        <div class="project-row-main">
          <span class="row-dot" style="background-color: ${dotColor};"></span>
          <div class="project-row-text">
            <div class="project-row-title-line">
              <span class="project-row-name" title="${this.escapeHtml(p.displayName)}">${this.escapeHtml(p.displayName)}</span>
              ${p.isPinned ? '<span class="badge badge-pinned">Pinned</span>' : ''}
              ${p.isArchived ? '<span class="badge badge-archived">Archived</span>' : ''}
            </div>
            <div class="project-row-meta font-mono-num">${this.escapeHtml(engineMeta)} · ${sessionLabel} · ${lastWorkedText}</div>
          </div>
        </div>

        <div class="project-row-right">
          <div class="stacked-progress-bar">${progressBarHtml}</div>
          <span class="row-duration font-mono-num">${totalHours}</span>
          <div class="row-actions" onclick="event.stopPropagation()">
            <button type="button" class="card-action-btn ${p.isPinned ? 'active-pin' : ''}"
                    title="${p.isPinned ? 'Unpin' : 'Pin'}"
                    onclick="app.togglePinProject(${p.id}, ${!p.isPinned})">
              ★
            </button>
            <div class="card-menu-wrap">
              <button type="button" class="card-menu-trigger" onclick="app.openProjectMenu(event, ${p.id})" title="Project options">•••</button>
              <div class="card-popover-menu" id="projectMenu-${p.id}" style="display: none;">
                <button type="button" class="card-popover-item" onclick="app.closeAllProjectMenus(); app.openRenameModal(${p.id})">Rename</button>
                <button type="button" class="card-popover-item" onclick="app.closeAllProjectMenus(); app.togglePinProject(${p.id}, ${!p.isPinned})">${p.isPinned ? 'Unpin' : 'Pin'}</button>
                <button type="button" class="card-popover-item" onclick="app.closeAllProjectMenus(); app.toggleArchiveProject(${p.id}, ${!p.isArchived})">${p.isArchived ? 'Unarchive' : 'Archive'}</button>
                <button type="button" class="card-popover-item" onclick="app.closeAllProjectMenus(); app.openMergeModal(${p.id})">Merge</button>
                <div class="card-popover-divider"></div>
                <button type="button" class="card-popover-item danger" onclick="app.closeAllProjectMenus(); app.deleteProject(${p.id})">Delete project</button>
              </div>
            </div>
          </div>
        </div>
      </div>
    `;
  },

  renderCreativeStudio() {
    const grid = document.getElementById('creativeStudioGrid');
    const countEl = document.getElementById('creativeAppsCount');
    if (!grid) return;

    const totalStandaloneSeconds = this.creativeApps.reduce((acc, a) => acc + a.totalSeconds, 0);
    if (countEl) countEl.textContent = `${this.creativeApps.length}`;

    if (this.creativeApps.length === 0 || totalStandaloneSeconds <= 0) {
      grid.innerHTML = `<div class="empty-row">No standalone creative or code sessions yet — open VS Code, Rider, Blender, Aseprite, Photoshop, Maya, ZBrush, or audio tools when no game engine is open.</div>`;
      return;
    }

    const search = (this.projectSearchQuery || '').toLowerCase();
    const visibleApps = search
      ? this.creativeApps.filter(a =>
          a.appName.toLowerCase().includes(search) ||
          a.discipline.toLowerCase().includes(search) ||
          a.recentFiles.some(f => f.detailLabel.toLowerCase().includes(search)))
      : this.creativeApps;

    if (visibleApps.length === 0) {
      grid.innerHTML = `<div class="empty-row">No standalone apps match “${this.escapeHtml(search)}”.</div>`;
      return;
    }

    const maxAppSeconds = Math.max(...this.creativeApps.map(a => a.totalSeconds), 1);
    grid.innerHTML = visibleApps.map(a => this.createCreativeRowHtml(a, maxAppSeconds)).join('');
  },

  createCreativeRowHtml(a, maxAppSeconds) {
    const totalTime = this.formatHoursMinutes(a.totalSeconds);
    const lastWorked = this.formatRelativeTime(a.lastWorkedAt);
    const barPct = Math.max(4, Math.min(100, Math.round((a.totalSeconds / maxAppSeconds) * 100)));
    const isExpanded = !!this.expandedCreativeApps[a.appName];
    const encodedApp = encodeURIComponent(a.appName);
    const accentColor = this.getDisciplineColor(a.discipline);

    const filesHtml = a.recentFiles.map(f => `
      <div class="recent-file-row">
        <span class="recent-file-name" title="${this.escapeHtml(f.detailLabel)}">${this.escapeHtml(f.detailLabel)}</span>
        <span class="recent-file-time">${this.formatHoursMinutes(f.totalSeconds)}</span>
      </div>
    `).join('');

    return `
      <div class="creative-item">
        <div class="creative-row">
          <div class="creative-row-main">
            <span class="row-dot" style="background-color: ${accentColor};"></span>
            <div class="project-row-text">
              <div class="project-row-title-line">
                <span class="project-row-name">${this.escapeHtml(a.appName)}</span>
                <span class="badge" style="color: ${accentColor};">${this.escapeHtml(a.discipline)}</span>
              </div>
              <div class="project-row-meta font-mono-num">${a.sessionCount} session${a.sessionCount === 1 ? '' : 's'} · ${lastWorked}</div>
            </div>
          </div>

          <div class="creative-row-right">
            <div class="single-progress-bar" title="${this.escapeHtml(a.appName)}: ${totalTime}">
              <div class="single-progress-fill" style="width: ${barPct}%; background-color: ${accentColor};"></div>
            </div>
            <span class="row-duration font-mono-num">${totalTime}</span>
            <button type="button" class="btn-bare btn-sm" onclick="app.toggleCreativeFiles(decodeURIComponent('${encodedApp}'))">
              ${a.recentFiles.length} file${a.recentFiles.length === 1 ? '' : 's'} ${isExpanded ? '▴' : '▾'}
            </button>
            <button type="button" class="btn-quiet btn-sm" onclick="app.openBundleModal(decodeURIComponent('${encodedApp}'))">
              Bundle
            </button>
            <button type="button" class="btn-bare btn-sm" style="color: var(--ink-muted);" title="Delete history" onclick="app.deleteCreativeApp(decodeURIComponent('${encodedApp}'))">
              <svg viewBox="0 0 24 24" width="13.5" height="13.5" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M3 6h18"/><path d="M19 6v14c0 1-1 2-2 2H7c-1 0-2-1-2-2V6"/><path d="M8 6V4c0-1 1-2 2-2h4c1 0 2 1 2 2v2"/></svg>
            </button>
          </div>
        </div>

        <div class="recent-files-panel" style="display: ${isExpanded ? 'flex' : 'none'};">
          ${filesHtml}
        </div>
      </div>
    `;
  },

  toggleCreativeFiles(appName) {
    this.expandedCreativeApps[appName] = !this.expandedCreativeApps[appName];
    this.renderCreativeStudio();
  },

  openBundleModal(appName) {
    const appData = this.creativeApps.find(a => a.appName === appName);
    if (!appData) return;

    document.getElementById('bundleAppName').value = appName;
    document.getElementById('bundleAppLabel').textContent = appName;
    document.getElementById('bundleNewProjectName').value = '';

    const filesList = document.getElementById('bundleFilesList');
    filesList.innerHTML = appData.recentFiles.map(f => `
      <label class="bundle-file-item">
        <span class="bundle-file-left">
          <input type="checkbox" class="bundle-file-checkbox" value="${this.escapeHtml(f.detailLabel)}" checked>
          <span class="recent-file-name">${this.escapeHtml(f.detailLabel)}</span>
        </span>
        <span class="recent-file-time">${this.formatHoursMinutes(f.totalSeconds)}</span>
      </label>
    `).join('');

    const select = document.getElementById('bundleExistingProjectSelect');
    const activeProjects = this.projects.filter(p => !p.isArchived);
    select.innerHTML = activeProjects.length > 0
      ? activeProjects.map(p => `<option value="${p.id}">${this.escapeHtml(p.displayName)}</option>`).join('')
      : '<option value="">No existing projects yet</option>';

    this.setBundleMode('new');
    document.getElementById('bundleModal').style.display = 'flex';
  },

  toggleAllBundleFiles() {
    const boxes = Array.from(document.querySelectorAll('.bundle-file-checkbox'));
    const allChecked = boxes.every(b => b.checked);
    boxes.forEach(b => { b.checked = !allChecked; });
  },

  setBundleMode(mode) {
    this.bundleMode = mode;
    document.getElementById('bundleModeNewBtn').classList.toggle('active', mode === 'new');
    document.getElementById('bundleModeExistingBtn').classList.toggle('active', mode === 'existing');
    document.getElementById('bundleNewProjectGroup').style.display = mode === 'new' ? 'flex' : 'none';
    document.getElementById('bundleExistingProjectGroup').style.display = mode === 'existing' ? 'flex' : 'none';
  },

  async executeBundleFiles() {
    const standaloneAppName = document.getElementById('bundleAppName').value;
    const selectedFiles = Array.from(document.querySelectorAll('.bundle-file-checkbox:checked')).map(cb => cb.value);

    if (selectedFiles.length === 0) {
      this.showToast('Select at least one file', 'error');
      return;
    }

    const payload = {
      standaloneAppName,
      detailLabels: selectedFiles,
      targetProjectId: null,
      newProjectName: null
    };

    if (this.bundleMode === 'new') {
      const name = document.getElementById('bundleNewProjectName').value.trim();
      if (!name) {
        this.showToast('Enter a custom project name', 'error');
        return;
      }
      payload.newProjectName = name;
    } else {
      const targetId = parseInt(document.getElementById('bundleExistingProjectSelect').value);
      if (!targetId) {
        this.showToast('Choose an existing project', 'error');
        return;
      }
      payload.targetProjectId = targetId;
    }

    try {
      const res = await fetch('/api/creative-studio/bundle', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(payload)
      });
      if (res.ok) {
        this.closeModal('bundleModal');
        await this.loadProjects();
        this.showToast(`Bundled ${selectedFiles.length} file(s)`, 'success');
      } else {
        const err = await res.json();
        this.showToast(err.error || 'Failed to bundle', 'error');
      }
    } catch {
      this.showToast('Error bundling files', 'error');
    }
  },

  closeAllProjectMenus() {
    document.querySelectorAll('.card-popover-menu').forEach(menu => {
      menu.style.display = 'none';
    });
  },

  openProjectMenu(event, projectId) {
    event.stopPropagation();
    const targetMenu = document.getElementById(`projectMenu-${projectId}`);
    if (!targetMenu) return;
    const isVisible = targetMenu.style.display === 'flex';
    this.closeAllProjectMenus();
    if (!isVisible) {
      targetMenu.style.display = 'flex';
    }
  },

  deleteProject(projectId) {
    const project = this.projects.find(p => p.id === projectId) || this.currentProject?.project;
    const name = project ? project.displayName : `#${projectId}`;
    this.openConfirmModal({
      title: `Delete ${name}?`,
      message: `All recorded sessions and activity logs for "${name}" will be permanently removed. This cannot be undone.`,
      confirmText: 'Delete project',
      danger: true,
      onConfirm: async () => {
        try {
          const res = await fetch(`/api/projects/${projectId}`, { method: 'DELETE' });
          if (res.ok) {
            this.showToast('Project deleted', 'success');
            if (this.currentView === 'projectAnalyticsView') {
              this.switchView('projectsView');
            } else {
              await this.loadProjects();
            }
          } else {
            this.showToast('Failed to delete project', 'error');
          }
        } catch {
          this.showToast('Error deleting project', 'error');
        }
      }
    });
  },

  deleteCreativeApp(appName) {
    this.openConfirmModal({
      title: `Delete ${appName}?`,
      message: `Permanently delete all standalone creative sessions for "${appName}"? This cannot be undone.`,
      confirmText: 'Delete history',
      danger: true,
      onConfirm: async () => {
        try {
          const res = await fetch(`/api/creative-studio/${encodeURIComponent(appName)}`, { method: 'DELETE' });
          if (res.ok) {
            this.showToast(`Deleted ${appName}`, 'success');
            await this.loadProjects();
          } else {
            this.showToast('Failed to delete standalone app', 'error');
          }
        } catch {
          this.showToast('Error deleting standalone app', 'error');
        }
      }
    });
  },

  async togglePinProject(projectId, isPinned) {
    try {
      const res = await fetch(`/api/projects/${projectId}`, {
        method: 'PATCH',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ isPinned })
      });
      if (res.ok) {
        this.loadProjects();
        this.showToast(isPinned ? 'Pinned' : 'Unpinned', 'success');
      }
    } catch {
      this.showToast('Failed to update project', 'error');
    }
  },

  async toggleArchiveProject(projectId, isArchived) {
    try {
      const res = await fetch(`/api/projects/${projectId}`, {
        method: 'PATCH',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ isArchived })
      });
      if (res.ok) {
        this.loadProjects();
        this.showToast(isArchived ? 'Archived' : 'Unarchived', 'success');
      }
    } catch {
      this.showToast('Failed to update project', 'error');
    }
  },

  openRenameModal(projectId) {
    const project = this.projects.find(p => p.id === projectId) || this.currentProject?.project;
    if (!project) return;
    document.getElementById('renameProjectId').value = projectId;
    document.getElementById('renameProjectInput').value = project.displayName;
    document.getElementById('renameModal').style.display = 'flex';
  },

  async saveProjectRename() {
    const id = document.getElementById('renameProjectId').value;
    const displayName = document.getElementById('renameProjectInput').value.trim();
    if (!displayName) return;

    try {
      const res = await fetch(`/api/projects/${id}`, {
        method: 'PATCH',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ displayName })
      });
      if (res.ok) {
        this.closeModal('renameModal');
        this.loadProjects();
        if (this.currentProject && this.currentProject.project.id == id) {
          this.openProjectAnalytics(id);
        }
        this.showToast('Renamed', 'success');
      }
    } catch {
      this.showToast('Failed to rename', 'error');
    }
  },

  openMergeModal(targetProjectId) {
    const target = this.projects.find(p => p.id === targetProjectId) || this.currentProject?.project;
    if (!target) return;

    document.getElementById('mergeTargetProjectId').value = targetProjectId;
    document.getElementById('mergeTargetProjectText').textContent = `Target: ${target.displayName} (#${target.id})`;

    const select = document.getElementById('mergeSourceSelect');
    select.innerHTML = this.projects
      .filter(p => p.id !== targetProjectId)
      .map(p => `<option value="${p.id}">${this.escapeHtml(p.displayName)} (${p.folderPath})</option>`)
      .join('');

    if (select.children.length === 0) {
      this.showToast('No other projects to merge', 'info');
      return;
    }

    document.getElementById('mergeModal').style.display = 'flex';
  },

  executeProjectMerge() {
    const targetId = document.getElementById('mergeTargetProjectId').value;
    const sourceId = document.getElementById('mergeSourceSelect').value;
    this.openConfirmModal({
      title: 'Confirm merge',
      message: 'All sessions from the selected project will move permanently into the target project.',
      confirmText: 'Merge projects',
      danger: false,
      onConfirm: async () => {
        try {
          const res = await fetch(`/api/projects/${targetId}/merge`, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ sourceProjectId: parseInt(sourceId) })
          });
          if (res.ok) {
            this.closeModal('mergeModal');
            this.loadProjects();
            this.showToast('Projects merged', 'success');
          } else {
            const err = await res.json();
            this.showToast(err.error || 'Failed to merge', 'error');
          }
        } catch {
          this.showToast('Error merging projects', 'error');
        }
      }
    });
  },

  async openProjectAnalytics(projectId) {
    this.switchView('projectAnalyticsView');
    try {
      const res = await fetch(`/api/projects/${projectId}/analytics`, { cache: 'no-store' });
      if (!res.ok) {
        this.showToast('Project not found', 'error');
        this.switchView('projectsView');
        return;
      }
      this.currentProject = await res.json();
      this.renderProjectAnalytics();
    } catch {
      this.showToast('Failed to load analytics', 'error');
    }
  },

  renderProjectAnalytics() {
    const { project, kpi, categoryBreakdown, hourlyDistribution, recentSessions } = this.currentProject;
    const dotColor = this.getEngineDotColor(project);
    const engineMeta = this.getEngineMetaText(project);

    const actions = document.getElementById('projectDetailActions');
    if (actions) {
      actions.innerHTML = `
        <button type="button" class="btn-quiet btn-sm" onclick="app.openRenameModal(${project.id})">Rename</button>
        <button type="button" class="btn-quiet btn-sm" onclick="app.toggleArchiveProject(${project.id}, ${!project.isArchived}); app.currentProject.project.isArchived = ${!project.isArchived}; app.renderProjectAnalytics();">${project.isArchived ? 'Unarchive' : 'Archive'}</button>
        <button type="button" class="btn-quiet btn-sm" onclick="app.openMergeModal(${project.id})">Merge</button>
        <button type="button" class="btn-danger btn-sm" onclick="app.deleteProject(${project.id})">Delete</button>
      `;
    }

    const header = document.getElementById('projectDetailHeader');
    header.innerHTML = `
      <p class="page-eyebrow font-mono-num" style="display:flex; align-items:center; gap:8px;">
        <span class="row-dot" style="background-color: ${dotColor};"></span>
        <span>${this.escapeHtml(engineMeta)} · ${kpi.totalSessions} session${kpi.totalSessions === 1 ? '' : 's'} · worked ${this.formatRelativeTime(project.lastWorkedAt)}</span>
      </p>
      <h1 class="page-title font-display">${this.escapeHtml(project.displayName)}</h1>
      <div class="detail-folder-path" title="Click to copy path" onclick="navigator.clipboard.writeText('${this.escapeHtml(project.folderPath).replace(/\\/g, '\\\\')}'); app.showToast('Path copied', 'info')">
        ${this.escapeHtml(project.folderPath)}
      </div>
    `;

    document.getElementById('kpiTotalTime').textContent = `${kpi.totalHours}h`;
    document.getElementById('kpiTotalSessions').textContent = `${kpi.totalSessions} sessions`;
    document.getElementById('kpiAvgSession').textContent = `${kpi.averageSessionMinutes}m`;
    document.getElementById('kpiStreak').textContent = `${kpi.currentStreakDays}d`;
    document.getElementById('kpiLongestStreak').textContent = `Best: ${kpi.longestStreakDays}d`;
    document.getElementById('kpiTopTool').textContent = (kpi.topTool || 'Engine').replace(/\.exe$/i, '');

    this.renderCategoryDoughnut(categoryBreakdown);
    this.renderCategoryList(categoryBreakdown);
    this.renderHourlyChart(hourlyDistribution);
    this.renderSessionsTable(recentSessions);
  },

  renderCategoryDoughnut(breakdown) {
    const ctx = document.getElementById('categoryDoughnutChart').getContext('2d');
    if (this.doughnutChart) this.doughnutChart.destroy();

    const surfaceBg = this.getCssVar('--bg-surface', '#1b1b18');

    this.doughnutChart = new Chart(ctx, {
      type: 'doughnut',
      data: {
        labels: breakdown.map(b => b.displayName),
        datasets: [{
          data: breakdown.map(b => Math.round(b.seconds / 3600 * 10) / 10),
          backgroundColor: breakdown.map(b => this.getCategoryColor(b.category)),
          borderWidth: 2,
          borderColor: surfaceBg
        }]
      },
      options: {
        responsive: true,
        maintainAspectRatio: false,
        plugins: {
          legend: { display: false },
          tooltip: {
            callbacks: { label: (item) => ` ${item.label}: ${item.raw}h` }
          }
        },
        cutout: '76%'
      }
    });
  },

  renderCategoryList(breakdown) {
    const list = document.getElementById('categoryBreakdownList');
    list.innerHTML = breakdown.map(b => `
      <div class="breakdown-row">
        <div class="breakdown-cat-name">
          <div class="breakdown-dot" style="background-color: ${this.getCategoryColor(b.category)};"></div>
          <span>${this.escapeHtml(b.displayName)}</span>
        </div>
        <div class="breakdown-stats">
          <span class="breakdown-hours">${this.formatHoursMinutes(b.seconds)}</span>
          <span class="breakdown-pct">${b.percentage}%</span>
        </div>
      </div>
    `).join('');
  },

  renderHourlyChart(hourly) {
    const ctx = document.getElementById('hourlyBarChart').getContext('2d');
    if (this.hourlyChart) this.hourlyChart.destroy();

    const accent = this.getCssVar('--accent', '#de9259');
    const tickColor = this.getCssVar('--ink-muted', '#6f6b63');
    const gridColor = this.getCssVar('--line', 'rgba(244,241,234,0.085)');

    const labels = hourly.map(h => {
      const hr = h.hour;
      const ampm = hr >= 12 ? 'p' : 'a';
      const formatted = hr % 12 === 0 ? 12 : hr % 12;
      return `${formatted}${ampm}`;
    });

    this.hourlyChart = new Chart(ctx, {
      type: 'bar',
      data: {
        labels,
        datasets: [{
          label: 'Active mins',
          data: hourly.map(h => Math.round(h.seconds / 60)),
          backgroundColor: accent,
          borderRadius: 3
        }]
      },
      options: {
        responsive: true,
        maintainAspectRatio: false,
        scales: {
          x: {
            grid: { display: false },
            ticks: { color: tickColor, font: { size: 10, family: 'JetBrains Mono' } }
          },
          y: {
            grid: { color: gridColor },
            ticks: { color: tickColor, font: { size: 10, family: 'JetBrains Mono' } }
          }
        },
        plugins: {
          legend: { display: false },
          tooltip: { callbacks: { label: (item) => ` ${item.raw}m` } }
        }
      }
    });
  },

  renderSessionsTable(sessions) {
    const tbody = document.getElementById('sessionsTableBody');
    if (!sessions || sessions.length === 0) {
      tbody.innerHTML = `<tr><td colspan="6" style="text-align: center; color: var(--ink-muted); padding: 28px;">No sessions recorded yet.</td></tr>`;
      return;
    }

    tbody.innerHTML = sessions.map(s => {
      const start = new Date(s.startTime);
      const end = new Date(s.endTime);
      const dateText = start.toLocaleDateString();
      const timeRange = `${start.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })} – ${end.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}`;
      const duration = this.formatDurationHms(s.totalActiveSeconds);

      const tot = s.totalActiveSeconds;
      const barHtml = tot > 0 ? `
        <div class="mini-category-bar">
          <div style="width: ${(s.unityEditorSeconds/tot)*100}%; background: var(--cat-unity);"></div>
          <div style="width: ${(s.codeIdeSeconds/tot)*100}%; background: var(--cat-code);"></div>
          <div style="width: ${(s.art3DSeconds/tot)*100}%; background: var(--cat-art);"></div>
          <div style="width: ${(s.audioSeconds/tot)*100}%; background: var(--cat-audio);"></div>
          <div style="width: ${(s.researchDocsSeconds/tot)*100}%; background: var(--cat-research);"></div>
        </div>
      ` : '<div class="mini-category-bar"></div>';

      return `
        <tr>
          <td class="font-mono-num">${dateText}</td>
          <td class="font-mono-num">${timeRange}</td>
          <td class="font-mono-num" style="color: var(--ink);">${duration}</td>
          <td>${barHtml}</td>
          <td style="color: var(--ink-muted);">${this.escapeHtml(s.note || '—')}</td>
          <td>
            <button type="button" class="btn-quiet btn-sm" onclick="app.openTrimModal(${s.id})">Trim</button>
          </td>
        </tr>
      `;
    }).join('');
  },

  openTrimModal(sessionId) {
    if (!this.currentProject) return;
    const session = this.currentProject.recentSessions.find(s => s.id === sessionId);
    if (!session) return;

    document.getElementById('trimSessionId').value = sessionId;
    document.getElementById('trimMinutesInput').value = '';

    const start = new Date(session.startTime);
    const end = new Date(session.endTime);
    document.getElementById('trimSessionMeta').innerHTML = `
      <div class="font-mono-num" style="font-size: 12px; color: var(--ink-secondary); margin-bottom: 14px; line-height: 1.6;">
        Session #${session.id} · ${start.toLocaleDateString()}<br>
        ${start.toLocaleTimeString()} – ${end.toLocaleTimeString()}<br>
        Duration: <strong style="color: var(--ink);">${this.formatDurationHms(session.totalActiveSeconds)}</strong>
      </div>
    `;

    document.getElementById('trimPreviewText').textContent = 'Select minutes to shave off end.';
    document.getElementById('trimModal').style.display = 'flex';
  },

  setShaveMinutes(mins) {
    document.getElementById('trimMinutesInput').value = mins;
    this.updateTrimPreview();
  },

  updateTrimPreview() {
    const mins = parseInt(document.getElementById('trimMinutesInput').value);
    const preview = document.getElementById('trimPreviewText');
    const sessionId = parseInt(document.getElementById('trimSessionId').value);
    const session = this.currentProject?.recentSessions.find(s => s.id === sessionId);

    if (!session || isNaN(mins) || mins <= 0) {
      preview.textContent = 'Enter minutes to shave off end.';
      return;
    }

    const remainingSec = Math.max(0, session.totalActiveSeconds - mins * 60);
    preview.innerHTML = `Shaving <strong>${mins}m</strong> → new duration: <strong style="color: var(--ink);">${this.formatDurationHms(remainingSec)}</strong>`;
  },

  async saveSessionTrim() {
    const sessionId = document.getElementById('trimSessionId').value;
    const mins = parseInt(document.getElementById('trimMinutesInput').value);
    if (isNaN(mins) || mins <= 0) {
      this.showToast('Enter valid minutes', 'error');
      return;
    }

    try {
      const res = await fetch(`/api/sessions/${sessionId}/trim`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ trimLastMinutes: mins })
      });
      if (res.ok) {
        this.closeModal('trimModal');
        this.showToast('Session trimmed', 'success');
        if (this.currentProject) this.openProjectAnalytics(this.currentProject.project.id);
      }
    } catch {
      this.showToast('Error trimming session', 'error');
    }
  },

  deleteCurrentSession() {
    const sessionId = document.getElementById('trimSessionId').value;
    this.openConfirmModal({
      title: 'Delete session?',
      message: 'This recorded session will be permanently removed.',
      confirmText: 'Delete session',
      danger: true,
      onConfirm: async () => {
        try {
          const res = await fetch(`/api/sessions/${sessionId}`, { method: 'DELETE' });
          if (res.ok) {
            this.closeModal('trimModal');
            this.showToast('Session deleted', 'success');
            if (this.currentProject) this.openProjectAnalytics(this.currentProject.project.id);
          }
        } catch {
          this.showToast('Failed to delete session', 'error');
        }
      }
    });
  },

  async loadGlobalStats() {
    try {
      const [globalRes, gamRes] = await Promise.all([
        fetch('/api/global-analytics', { cache: 'no-store' }),
        fetch('/api/gamification', { cache: 'no-store' })
      ]);
      if (gamRes.ok) {
        this.gamification = await gamRes.json();
        this.renderHeaderUser();
      }
      if (globalRes.ok) {
        const data = await globalRes.json();
        this.renderGlobalStats(data);
      }
    } catch {
      this.showToast('Failed to load stats', 'error');
    }
  },

  renderGlobalStats(data) {
    this.globalAnalyticsData = data;
    document.getElementById('globalLifetimeHours').textContent = `${data.lifetimeHours}h`;
    document.getElementById('globalTotalSessions').textContent = `${data.totalSessions} sessions`;

    if (this.gamification) {
      const { devLevel, streak } = this.gamification;
      document.getElementById('globalDevLevel').textContent = `${devLevel.level}`;
      const hrsIn = (devLevel.secondsIntoCurrentLevel / 3600).toFixed(1);
      document.getElementById('globalLevelProgress').textContent = `${hrsIn}h / 5.0h to level ${devLevel.level + 1}`;
      document.getElementById('globalCurrentStreak').innerHTML = `${streak.currentStreakDays}d ${this.renderMilestoneBadgeHtml(streak.milestoneBadge)}`;
      document.getElementById('globalActiveDays').textContent = `${data.totalActiveDays} days · best ${streak.longestStreakDays}d`;
    } else {
      document.getElementById('globalCurrentStreak').textContent = `${data.currentStreakDays}d`;
      document.getElementById('globalActiveDays').textContent = `${data.totalActiveDays} days · best ${data.longestStreakDays}d`;
    }

    document.getElementById('globalPeakDay').textContent = data.mostProductiveDayOfWeek || 'None';
    document.getElementById('globalTotalProjects').textContent = `${data.totalProjects} project${data.totalProjects === 1 ? '' : 's'} tracked`;

    this.renderHeatmapGrid('globalHeatmapGrid', 'heatmapTooltip', data.heatmap || []);
    this.renderGlobalActivityChart();

    const list = document.getElementById('globalCategoryList');
    list.innerHTML = (data.categoryTotals || []).map(c => `
      <div class="breakdown-row">
        <div class="breakdown-cat-name">
          <div class="breakdown-dot" style="background-color: ${this.getCategoryColor(c.category)};"></div>
          <span>${this.escapeHtml(c.displayName)}</span>
        </div>
        <div class="breakdown-stats">
          <span class="breakdown-hours">${this.formatHoursMinutes(c.seconds)}</span>
          <span class="breakdown-pct">${c.percentage}%</span>
        </div>
      </div>
    `).join('');
  },

  setGlobalActivityRange(range) {
    this.globalActivityRange = range;
    document.querySelectorAll('#globalActivityTabs .u-tab').forEach(btn => {
      btn.classList.toggle('active', btn.dataset.range === range);
    });
    const titleEl = document.getElementById('globalActivityTitle');
    if (titleEl) {
      titleEl.textContent = range === 'weekly'
        ? 'Weekly activity'
        : range === 'daily'
          ? 'Daily activity'
          : 'Monthly activity';
    }
    this.renderGlobalActivityChart();
  },

  renderGlobalActivityChart() {
    if (!this.globalAnalyticsData) return;
    const range = this.globalActivityRange;
    const seriesData = range === 'weekly'
      ? (this.globalAnalyticsData.weeklyBreakdown || [])
      : range === 'daily'
        ? (this.globalAnalyticsData.dailyBreakdown || [])
        : (this.globalAnalyticsData.monthlyBreakdown || []);
    this.renderMonthlyChart(seriesData);
  },

  renderHeatmapGrid(gridId, tooltipId, heatmapDays) {
    const grid = document.getElementById(gridId);
    if (!grid) return;

    grid.innerHTML = heatmapDays.map(day => `
      <div class="heatmap-cell level-${day.level}"
           onmouseenter="app.showHeatmapTooltip(event, '${tooltipId}', '${day.date}', ${day.seconds})"
           onmouseleave="app.hideHeatmapTooltip('${tooltipId}')">
      </div>
    `).join('');

    const container = grid.closest('.heatmap-scroll-container');
    if (container) {
      requestAnimationFrame(() => {
        container.scrollLeft = container.scrollWidth;
      });
    }
  },

  showHeatmapTooltip(event, tooltipId, dateStr, seconds) {
    const tooltip = document.getElementById(tooltipId);
    if (!tooltip) return;
    const formattedDate = new Date(dateStr + 'T00:00:00').toLocaleDateString(undefined, {
      weekday: 'short', year: 'numeric', month: 'short', day: 'numeric'
    });
    tooltip.innerHTML = `<strong>${formattedDate}</strong><br><span class="font-mono-num">${this.formatHoursMinutes(seconds)}</span>`;
    tooltip.style.left = `${event.clientX + 12}px`;
    tooltip.style.top = `${event.clientY - 46}px`;
    tooltip.style.display = 'block';
  },

  hideHeatmapTooltip(tooltipId) {
    const tooltip = document.getElementById(tooltipId);
    if (tooltip) tooltip.style.display = 'none';
  },

  renderMonthlyChart(monthlyBreakdown) {
    const ctx = document.getElementById('monthlyStackedChart').getContext('2d');
    if (this.monthlyChart) this.monthlyChart.destroy();

    const labels = monthlyBreakdown.map(m => m.month);
    const projectMap = {};
    const accent = this.getCssVar('--accent', '#de9259');
    const surfaceBg = this.getCssVar('--bg-surface', '#1b1b18');
    const tickColor = this.getCssVar('--ink-muted', '#6f6b63');
    const legendColor = this.getCssVar('--ink-secondary', '#a29e95');
    const gridColor = this.getCssVar('--line', 'rgba(244,241,234,0.085)');

    const palette = [
      accent,
      this.getCssVar('--cat-unity', '#6e9ec2'),
      this.getCssVar('--cat-code', '#6ea884'),
      this.getCssVar('--cat-art', '#9b86b8'),
      this.getCssVar('--cat-research', '#d4a64a'),
      this.getCssVar('--cat-audio', '#c9726b'),
      '#5ea39d',
      '#b88c6f',
      '#7d92b8',
      '#a87f96'
    ];
    let colorIdx = 0;

    monthlyBreakdown.forEach(m => {
      m.projects.forEach(p => {
        if (!projectMap[p.projectId]) {
          projectMap[p.projectId] = {
            name: p.projectName,
            color: palette[colorIdx % palette.length]
          };
          colorIdx++;
        }
      });
    });

    const datasets = Object.keys(projectMap).map(pid => {
      const pInfo = projectMap[pid];
      return {
        label: pInfo.name,
        data: monthlyBreakdown.map(m => {
          const found = m.projects.find(p => p.projectId == pid);
          return found ? Math.round(found.seconds / 3600 * 10) / 10 : 0;
        }),
        borderColor: pInfo.color,
        backgroundColor: this.hexToRgba(pInfo.color, 0.12),
        borderWidth: 2,
        tension: 0.36,
        fill: Object.keys(projectMap).length <= 2,
        pointRadius: 3,
        pointHoverRadius: 5,
        pointBackgroundColor: pInfo.color,
        pointBorderColor: surfaceBg,
        pointBorderWidth: 1.5
      };
    });

    if (datasets.length === 0) {
      datasets.push({
        label: 'Total',
        data: monthlyBreakdown.map(m => Math.round((m.totalSeconds || 0) / 3600 * 10) / 10),
        borderColor: accent,
        backgroundColor: this.hexToRgba(accent, 0.14),
        borderWidth: 2,
        tension: 0.36,
        fill: true,
        pointRadius: 3,
        pointHoverRadius: 5,
        pointBackgroundColor: accent
      });
    }

    this.monthlyChart = new Chart(ctx, {
      type: 'line',
      data: { labels, datasets },
      options: {
        responsive: true,
        maintainAspectRatio: false,
        interaction: {
          mode: 'index',
          intersect: false
        },
        scales: {
          x: {
            grid: { display: false },
            ticks: { color: tickColor, font: { family: 'JetBrains Mono', size: 10.5 } }
          },
          y: {
            beginAtZero: true,
            grid: { color: gridColor },
            ticks: { color: tickColor, font: { family: 'JetBrains Mono', size: 10.5 } },
            title: { display: true, text: 'hours', color: tickColor, font: { size: 10.5 } }
          }
        },
        plugins: {
          legend: {
            labels: { color: legendColor, font: { size: 11, family: 'DM Sans' }, usePointStyle: true, boxWidth: 6 }
          },
          tooltip: {
            callbacks: {
              label: (item) => ` ${item.dataset.label}: ${item.raw}h`
            }
          }
        }
      }
    });
  },

  hexToRgba(hex, alpha) {
    if (!hex || !hex.startsWith('#') || hex.length < 7) return `rgba(222, 146, 89, ${alpha})`;
    const r = parseInt(hex.slice(1, 3), 16);
    const g = parseInt(hex.slice(3, 5), 16);
    const b = parseInt(hex.slice(5, 7), 16);
    return `rgba(${r}, ${g}, ${b}, ${alpha})`;
  },

  async loadGamification() {
    try {
      const res = await fetch('/api/gamification', { cache: 'no-store' });
      if (!res.ok) return;
      this.gamification = await res.json();
      this.renderHeaderUser();
    } catch { }
  },

  renderHeaderUser() {
    if (!this.gamification) return;
    const { displayName, isCreator, equippedTag, devLevel, streak } = this.gamification;

    const nameEl = document.getElementById('headerUsername');
    const avatarEl = document.getElementById('headerAvatarInitial');
    const tagEl = document.getElementById('headerEquippedTag');
    const badgeEl = document.getElementById('headerMilestoneBadge');
    const lvEl = document.getElementById('headerDevLevel');
    const xpEl = document.getElementById('headerXpFill');

    const safeName = displayName || 'dev';
    if (nameEl) nameEl.textContent = safeName;
    if (avatarEl) avatarEl.textContent = safeName.trim().charAt(0).toUpperCase() || 'D';
    if (tagEl) tagEl.innerHTML = this.renderUserTagsHtml(isCreator, equippedTag);
    if (badgeEl) badgeEl.innerHTML = this.renderMilestoneBadgeHtml(streak.milestoneBadge);
    if (lvEl) lvEl.textContent = `${devLevel.level}`;
    if (xpEl) xpEl.style.width = `${devLevel.progressPercent}%`;
  },

  async loadLeaderboard(showToastOnRefresh = false) {
    try {
      const url = `/api/leaderboard?scope=${encodeURIComponent(this.leaderboardScope)}&period=${encodeURIComponent(this.leaderboardTab)}`;
      const res = await fetch(url, { cache: 'no-store' });
      if (!res.ok) return;
      this.leaderboard = await res.json();
      this.renderFriendsView();
      if (showToastOnRefresh) {
        this.showToast(this.leaderboard.supabaseConfigured ? 'Synced' : 'Refreshed', 'info');
      }
    } catch {
      this.showToast('Failed to load leaderboard', 'error');
    }
  },

  setLeaderboardScope(scope) {
    this.leaderboardScope = scope;
    document.querySelectorAll('#leaderboardScopeTabs .seg-btn').forEach(btn => {
      btn.classList.toggle('active', btn.dataset.scope === scope);
    });
    this.loadLeaderboard(false);
  },

  setLeaderboardTab(tab) {
    this.leaderboardTab = tab;
    document.querySelectorAll('#leaderboardTabs .u-tab').forEach(btn => {
      btn.classList.toggle('active', btn.dataset.board === tab);
    });
    if (this.leaderboardScope === 'everyone') {
      this.loadLeaderboard(false);
    } else {
      this.renderLeaderboardTable();
    }
  },

  renderFriendsView() {
    if (!this.leaderboard) return;
    const lb = this.leaderboard;
    const self = lb.self;
    const isGlobal = this.leaderboardScope === 'everyone';

    document.getElementById('profileDisplayName').textContent = self.displayName;
    document.getElementById('profileEquippedTag').innerHTML = this.renderUserTagsHtml(self.isCreator, self.equippedTag);
    document.getElementById('profileMilestoneBadge').innerHTML = this.renderMilestoneBadgeHtml(self.milestoneBadge);
    document.getElementById('profileLevelChip').textContent = `${self.devLevel}`;
    document.getElementById('profileMetaLine').textContent =
      `${this.formatHoursMinutes(self.weekSeconds)} week · ${this.formatHoursMinutes(self.monthSeconds)} month · ${this.formatHoursMinutes(self.totalSeconds)} all-time`;
    document.getElementById('profileFriendCode').textContent = self.friendCode;

    const addBar = document.getElementById('addFriendBar');
    if (addBar) addBar.style.display = isGlobal ? 'none' : 'flex';

    const presenceCard = document.getElementById('livePresenceCard');
    if (presenceCard) presenceCard.style.display = isGlobal ? 'none' : 'block';

    const badge = document.getElementById('syncStatusBadge');
    const railSyncLabel = document.getElementById('railSyncLabel');
    const railSyncDot = document.getElementById('railSyncDot');

    if (lb.supabaseConfigured && !lb.lastSyncError) {
      badge.textContent = 'Synced';
      badge.style.color = 'var(--good)';
      if (railSyncLabel) railSyncLabel.textContent = 'Synced';
      if (railSyncDot) railSyncDot.style.backgroundColor = 'var(--good)';
    } else if (lb.supabaseConfigured && lb.lastSyncError) {
      badge.textContent = 'Sync error';
      badge.style.color = 'var(--bad)';
      if (railSyncLabel) railSyncLabel.textContent = 'Sync error';
      if (railSyncDot) railSyncDot.style.backgroundColor = 'var(--bad)';
    } else {
      badge.textContent = 'Local only';
      badge.style.color = 'var(--ink-muted)';
      if (railSyncLabel) railSyncLabel.textContent = 'Local only';
      if (railSyncDot) railSyncDot.style.backgroundColor = 'var(--ink-muted)';
    }

    const errText = document.getElementById('syncLastErrorText');
    if (errText) {
      errText.textContent = lb.lastSyncError
        ? `Error: ${lb.lastSyncError}`
        : (lb.lastSyncAtUtc ? `Synced ${this.formatRelativeTime(lb.lastSyncAtUtc)}` : 'Auto-syncs every 60s');
    }

    const presenceGrid = document.getElementById('onlinePresenceGrid');
    const onlineBadge = document.getElementById('onlineCountBadge');
    const online = lb.onlinePresence || [];
    onlineBadge.textContent = `${online.length} online`;

    if (online.length === 0) {
      presenceGrid.innerHTML = `<div style="grid-column: 1 / -1; color: var(--ink-muted); font-size: 12.5px; padding: 6px 0;">No friends active in the last 10 minutes.</div>`;
    } else {
      presenceGrid.innerHTML = online.map(u => `
        <div class="presence-card">
          <div class="presence-header">
            <div class="presence-user">
              <span class="online-dot"></span>
              <button type="button" class="profile-link-btn" onclick="app.openPublicProfile('${u.isSelf ? 'self' : this.escapeHtml(u.friendCode)}')">${this.escapeHtml(u.displayName)}${u.isSelf ? ' (you)' : ''}</button>
              ${this.renderUserTagsHtml(u.isCreator, u.equippedTag)}
              ${this.renderMilestoneBadgeHtml(u.milestoneBadge)}
            </div>
            <span class="mt-level-chip">${u.devLevel}</span>
          </div>
          <div class="presence-status-pill">${this.escapeHtml(u.liveStatus)}</div>
          <div class="presence-activity">${this.escapeHtml(u.currentActivity)}</div>
          <div class="presence-stats-row">Today: ${this.formatHoursMinutes(u.todaySeconds)}</div>
        </div>
      `).join('');
    }

    this.renderLeaderboardTable();
  },

  renderLeaderboardTable() {
    if (!this.leaderboard) return;
    const { entries, globalEntries, currentWeekRangeLabel, currentMonthLabel } = this.leaderboard;
    const tab = this.leaderboardTab;
    const isGlobal = this.leaderboardScope === 'everyone';

    const titleEl = document.getElementById('leaderboardCardTitle');
    const subLabel = document.getElementById('leaderboardSubLabel');
    const metricHeader = document.getElementById('leaderboardMetricHeader');

    if (titleEl) {
      titleEl.textContent = isGlobal ? 'Global top 50' : 'Friends leaderboard';
    }

    if (tab === 'weekly') {
      subLabel.textContent = `Monday – Sunday (${currentWeekRangeLabel || ''})`;
      metricHeader.textContent = 'Weekly';
    } else if (tab === 'monthly') {
      subLabel.textContent = currentMonthLabel || 'This month';
      metricHeader.textContent = 'Monthly';
    } else {
      subLabel.textContent = 'Lifetime tracked hours';
      metricHeader.textContent = 'All-time';
    }

    const sourceList = isGlobal ? (globalEntries || []) : (entries || []);
    const sorted = [...sourceList].sort((a, b) => {
      if (tab === 'weekly') return b.weekSeconds - a.weekSeconds || b.totalSeconds - a.totalSeconds;
      if (tab === 'monthly') return b.monthSeconds - a.monthSeconds || b.totalSeconds - a.totalSeconds;
      return b.totalSeconds - a.totalSeconds;
    }).slice(0, isGlobal ? 50 : sourceList.length);

    const tbody = document.getElementById('leaderboardTableBody');
    if (sorted.length === 0) {
      tbody.innerHTML = `<tr><td colspan="5" style="text-align: center; color: var(--ink-muted); padding: 26px;">No leaderboard entries yet.</td></tr>`;
      return;
    }

    tbody.innerHTML = sorted.map((u, idx) => {
      const rankNum = idx + 1;
      const metricValue = tab === 'weekly'
        ? this.formatHoursMinutes(u.weekSeconds)
        : tab === 'monthly'
          ? this.formatHoursMinutes(u.monthSeconds)
          : this.formatHoursMinutes(u.totalSeconds);

      const targetCode = u.isSelf ? 'self' : this.escapeHtml(u.friendCode);
      const isActivelyWorking = u.isOnlineNow && u.liveStatus && u.liveStatus !== 'Idle' && u.liveStatus !== 'Offline';
      const liveBadgeHtml = isActivelyWorking
        ? `<span class="lb-live-badge active" title="${this.escapeHtml(u.currentActivity || u.liveStatus)}">${this.escapeHtml(u.liveStatus)}</span>`
        : (u.isOnlineNow
          ? `<span class="lb-live-badge idle">Online</span>`
          : `<span class="lb-live-badge offline">${this.escapeHtml(u.currentActivity || 'Offline')}</span>`);

      return `
        <tr class="${u.isSelf ? 'leaderboard-self-row' : ''}">
          <td class="font-mono-num" style="color: var(--ink-muted);">${rankNum}</td>
          <td>
            <div style="display: flex; align-items: center; gap: 7px; flex-wrap: wrap;">
              ${u.isOnlineNow ? '<span class="online-dot" title="Online"></span>' : ''}
              <button type="button" class="profile-link-btn" onclick="app.openPublicProfile('${targetCode}')">${this.escapeHtml(u.displayName)}${u.isSelf ? ' (you)' : ''}</button>
              ${this.renderUserTagsHtml(u.isCreator, u.equippedTag)}
              ${this.renderMilestoneBadgeHtml(u.milestoneBadge)}
              ${liveBadgeHtml}
            </div>
            <div class="font-mono-num" style="font-size: 11px; color: var(--ink-muted); margin-top: 2px;">${this.escapeHtml(u.friendCode)}</div>
          </td>
          <td><span class="mt-level-chip">${u.devLevel}</span></td>
          <td class="font-mono-num" style="text-align: right; color: var(--accent); font-weight: 500;">${metricValue}</td>
          <td style="text-align: right;">
            ${!isGlobal && !u.isSelf ? `<button type="button" class="btn-danger btn-sm" onclick="app.removeFriend('${this.escapeHtml(u.friendCode)}')">Remove</button>` : ''}
          </td>
        </tr>
      `;
    }).join('');
  },

  async openPublicProfile(friendCode = 'self') {
    this.viewingFriendCode = friendCode || 'self';
    this.currentView = 'publicProfileView';

    document.querySelectorAll('.top-icon-btn, .mob-nav-btn').forEach(btn => {
      btn.classList.toggle('active', btn.dataset.view === 'publicProfileView');
    });
    document.querySelectorAll('.view-panel').forEach(panel => {
      panel.classList.toggle('active', panel.id === 'publicProfileView');
    });

    window.scrollTo(0, 0);

    try {
      const res = await fetch(`/api/public-profile/${encodeURIComponent(this.viewingFriendCode)}`, { cache: 'no-store' });
      if (!res.ok) {
        this.showToast('Profile not synced yet', 'info');
        return;
      }
      this.currentPublicProfile = await res.json();
      this.renderPublicProfile();
    } catch {
      this.showToast('Failed to load profile', 'error');
    }
  },

  renderPublicProfile() {
    const p = this.currentPublicProfile;
    if (!p) return;

    const navBar = document.getElementById('publicProfileNavBar');
    if (navBar) navBar.style.display = p.isSelf ? 'none' : 'flex';

    document.getElementById('publicProfileHeading').textContent = p.isSelf ? 'Public profile' : 'Developer profile';
    document.getElementById('pubDisplayName').textContent = p.displayName || 'dev';
    const avatarEl = document.getElementById('pubAvatarInitial');
    if (avatarEl) avatarEl.textContent = (p.displayName || 'D').trim().charAt(0).toUpperCase() || 'D';

    document.getElementById('pubEquippedTagSlot').innerHTML = this.renderUserTagsHtml(p.isCreator, p.equippedTag);
    document.getElementById('pubMilestoneSlot').innerHTML = this.renderMilestoneBadgeHtml(p.milestoneBadge);
    document.getElementById('pubLevelBadge').textContent = `${p.devLevel}`;

    const joinedDate = p.joinedAt
      ? new Date(p.joinedAt).toLocaleDateString(undefined, { year: 'numeric', month: 'short', day: 'numeric' })
      : '—';
    document.getElementById('pubJoinedText').textContent = `Joined ${joinedDate}`;
    document.getElementById('pubFriendCodeText').textContent = p.friendCode;

    const liveWrap = document.getElementById('pubLiveStatusDotWrap');
    liveWrap.innerHTML = p.isOnlineNow
      ? `· <span class="online-dot" style="display:inline-block; vertical-align:middle;"></span> <span>${this.escapeHtml(p.liveStatus || 'Online')}</span>`
      : '';

    document.getElementById('pubXpFill').style.width = `${p.levelProgressPercent || 0}%`;
    document.getElementById('pubXpLabel').textContent = `${p.levelProgressPercent || 0}%`;

    document.getElementById('pubTotalHours').textContent = this.formatHoursMinutes(p.totalSeconds);
    document.getElementById('pubMonthHours').textContent = this.formatHoursMinutes(p.monthSeconds);
    document.getElementById('pubWeekHours').textContent = this.formatHoursMinutes(p.weekSeconds);
    document.getElementById('pubStreakText').textContent = `${p.currentStreak}d`;
    const bestEl = document.getElementById('pubStreakBestText');
    if (bestEl) bestEl.textContent = `Best ${p.longestStreak}d`;

    const badgesGrid = document.getElementById('pubBadgesGrid');
    badgesGrid.innerHTML = (p.badges || []).map(b => {
      const clsState = `${b.isUnlocked ? 'unlocked' : 'locked'} ${b.isEquipped ? 'equipped' : ''}`;
      const tagPill = this.renderTagObjectHtml(b);
      const actionBtn = p.isSelf && b.isUnlocked
        ? `<button type="button" class="${b.isEquipped ? 'btn-bare btn-sm' : 'btn-quiet btn-sm'}" onclick="app.equipProfileTag('${this.escapeHtml(b.isEquipped ? '' : b.id)}')">${b.isEquipped ? 'Unequip' : 'Equip'}</button>`
        : '';

      return `
        <div class="badge-showcase-card ${clsState}">
          <div class="badge-showcase-top">
            ${tagPill}
            <span class="font-mono-num" style="font-size: 10.5px; color: var(--ink-muted);">${this.escapeHtml(b.requirementLabel)}</span>
          </div>
          <div class="badge-showcase-desc">${this.escapeHtml(b.tooltip)}</div>
          <div class="badge-showcase-actions">
            <span class="font-mono-num" style="font-size: 10.5px; color: ${b.isUnlocked ? 'var(--good)' : 'var(--ink-muted)'};">
              ${b.isEquipped ? 'Equipped' : (b.isUnlocked ? 'Unlocked' : 'Locked')}
            </span>
            ${actionBtn}
          </div>
        </div>
      `;
    }).join('');

    this.renderHeatmapGrid('pubHeatmapGrid', 'pubHeatmapTooltip', p.heatmap || []);

    const softList = document.getElementById('pubSoftwareList');
    const tools = p.topTools || [];
    if (tools.length === 0) {
      softList.innerHTML = `<div style="color: var(--ink-muted); font-size: 12.5px; padding: 8px 0;">No software activity logged yet.</div>`;
    } else {
      const maxSec = Math.max(...tools.map(t => t.seconds), 1);
      softList.innerHTML = tools.map(t => {
        const pct = Math.max(4, Math.round((t.seconds / maxSec) * 100));
        const col = this.getCategoryColor(t.category);
        return `
          <div class="software-row">
            <div class="software-row-head">
              <span class="software-name">${this.escapeHtml(t.name)}</span>
              <span class="software-time">${this.formatHoursMinutes(t.seconds)}</span>
            </div>
            <div class="software-bar-bg">
              <div class="software-bar-fill" style="width: ${pct}%; background-color: ${col};"></div>
            </div>
          </div>
        `;
      }).join('');
    }

    const catList = document.getElementById('pubCategoryList');
    catList.innerHTML = (p.categories || []).map(c => `
      <div class="breakdown-row">
        <div class="breakdown-cat-name">
          <div class="breakdown-dot" style="background-color: ${this.getCategoryColor(c.category)};"></div>
          <span>${this.escapeHtml(c.displayName)}</span>
        </div>
        <div class="breakdown-stats">
          <span class="breakdown-hours">${this.formatHoursMinutes(c.seconds)}</span>
          <span class="breakdown-pct">${c.percentage}%</span>
        </div>
      </div>
    `).join('');
  },

  async equipProfileTag(tagId) {
    try {
      const res = await fetch('/api/profile/equip-tag', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ tagId: tagId || null })
      });
      if (res.ok) {
        const data = await res.json();
        this.currentPublicProfile = data.profile;
        this.renderPublicProfile();
        await this.loadGamification();
        this.showToast(tagId ? `Equipped ${tagId}` : 'Tag unequipped', 'success');
      }
    } catch {
      this.showToast('Failed to equip tag', 'error');
    }
  },

  renderUserTagsHtml(isCreator, equippedTag) {
    let html = '';
    if (isCreator) {
      html += this.renderEquippedTagHtml('CREATOR');
    }
    if (equippedTag && equippedTag !== 'CREATOR') {
      html += this.renderEquippedTagHtml(equippedTag);
    }
    return html;
  },

  getTagMetadata(tagId) {
    const map = {
      'CREATOR': {
        id: 'CREATOR',
        name: '</> CREATOR',
        tooltip: 'Built TickRate',
        cls: 'rare-tag-creator',
        icon: '<svg viewBox="0 0 24 24" width="11" height="11" fill="currentColor"><path d="M5 16L3 5l5.5 5L12 4l3.5 6L21 5l-2 11H5zm14 3c0 .6-.4 1-1 1H6c-.6 0-1-.4-1-1v-1h14v1z"/></svg>'
      },
      '0x3E8': {
        id: '0x3E8',
        name: '0x3E8',
        tooltip: 'Logged 1,000+ hours writing code',
        cls: 'rare-tag-0x3e8',
        icon: '<svg viewBox="0 0 24 24" width="11" height="11" fill="currentColor"><path d="M9.4 16.6L4.8 12l4.6-4.6L8 6l-6 6 6 6 1.4-1.4zm5.2 0l4.6-4.6-4.6-4.6L16 6l6 6-6 6-1.4-1.4z"/></svg>'
      },
      '#FF00FF': {
        id: '#FF00FF',
        name: '#FF00FF',
        tooltip: 'Logged 1,000+ hours in Art & 3D tools',
        cls: 'rare-tag-ff00ff',
        icon: '<svg viewBox="0 0 24 24" width="11" height="11" fill="currentColor"><path d="M12 3c-4.97 0-9 4.03-9 9s4.03 9 9 9c.83 0 1.5-.67 1.5-1.5 0-.39-.15-.74-.39-1.01-.23-.26-.38-.61-.38-.99 0-.83.67-1.5 1.5-1.5H16c2.76 0 5-2.24 5-5 0-4.42-4.03-8-9-8z"/></svg>'
      },
      '0dBFS': {
        id: '0dBFS',
        name: '0dBFS',
        tooltip: 'Logged 1,000+ hours in Audio tools',
        cls: 'rare-tag-0dbfs',
        icon: '<svg viewBox="0 0 24 24" width="11" height="11" fill="currentColor"><path d="M12 3v10.55c-.59-.34-1.27-.55-2-.55-2.21 0-4 1.79-4 4s1.79 4 4 4 4-1.79 4-4V7h4V3h-6z"/></svg>'
      },
      'World Origin': {
        id: 'World Origin',
        name: 'World Origin',
        tooltip: 'Logged 1,000+ hours in GameEditor',
        cls: 'rare-tag-worldorigin',
        icon: '<svg viewBox="0 0 24 24" width="11" height="11" fill="currentColor"><path d="M12 2L2 7l10 5 10-5-10-5zm0 11.5L4.5 9.8v6.7L12 20l7.5-3.5V9.8L12 13.5z"/></svg>'
      },
      'SINGULARITY': {
        id: 'SINGULARITY',
        name: 'SINGULARITY',
        tooltip: '10,000 hours logged in a single discipline.',
        cls: 'rare-tag-singularity',
        icon: '<svg viewBox="0 0 24 24" width="11" height="11" fill="currentColor"><path d="M12 2l2.4 7.2H22l-6 4.8 2.4 7.2L12 16.8 5.6 21.2 8 14 2 9.2h7.6L12 2z"/></svg>'
      }
    };
    return map[tagId] || null;
  },

  renderEquippedTagHtml(tagId) {
    if (!tagId) return '';
    const meta = this.getTagMetadata(tagId);
    if (!meta) return '';
    return `<span class="rare-tag ${meta.cls}" title="${this.escapeHtml(meta.tooltip)}">${meta.icon}<span>${this.escapeHtml(meta.name)}</span></span>`;
  },

  renderTagObjectHtml(tagObj) {
    const meta = this.getTagMetadata(tagObj.id);
    const cls = meta ? meta.cls : 'rare-tag-creator';
    const icon = meta ? meta.icon : '';
    return `<span class="rare-tag ${cls}" title="${this.escapeHtml(tagObj.tooltip)}">${icon}<span>${this.escapeHtml(tagObj.name)}</span></span>`;
  },

  renderMilestoneBadgeHtml(badge) {
    if (!badge) return '';
    const map = {
      '3d': { title: '3-day streak', cls: 'milestone-3d' },
      '7d': { title: '7-day streak', cls: 'milestone-7d' },
      '14d': { title: '14-day streak', cls: 'milestone-14d' },
      '30d': { title: '30-day streak', cls: 'milestone-30d' },
      '60d': { title: '60-day streak', cls: 'milestone-60d' }
    };
    const info = map[badge];
    if (!info) return '';
    return `<span class="milestone-badge ${info.cls}" title="${info.title}">${badge}</span>`;
  },

  copyFriendCode() {
    const code = document.getElementById('profileFriendCode')?.textContent;
    if (!code) return;
    navigator.clipboard.writeText(code);
    this.showToast(`Copied ${code}`, 'success');
  },

  async saveQuickProfile() {
    const name = document.getElementById('quickDisplayNameInput').value.trim();
    if (!name) return;
    try {
      const res = await fetch('/api/profile', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ displayName: name })
      });
      if (res.ok) {
        document.getElementById('quickDisplayNameInput').value = '';
        await this.loadSettings();
        await this.loadGamification();
        await this.loadLeaderboard(false);
        this.showToast('Display name updated', 'success');
      }
    } catch {
      this.showToast('Failed to update name', 'error');
    }
  },

  async addFriend() {
    const code = document.getElementById('addFriendCodeInput').value.trim();
    const alias = document.getElementById('addFriendAliasInput').value.trim();
    if (!code) {
      this.showToast('Enter a FriendCode', 'error');
      return;
    }
    try {
      const res = await fetch('/api/friends', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ friendCode: code, alias: alias || null })
      });
      if (res.ok) {
        const data = await res.json();
        document.getElementById('addFriendCodeInput').value = '';
        document.getElementById('addFriendAliasInput').value = '';
        this.leaderboard = data.leaderboard;
        this.renderFriendsView();
        this.showToast(`Added ${code.toUpperCase()}`, 'success');
      }
    } catch {
      this.showToast('Failed to add friend', 'error');
    }
  },

  removeFriend(friendCode) {
    this.openConfirmModal({
      title: 'Remove friend?',
      message: `Remove "${friendCode}" from your friends list?`,
      confirmText: 'Remove',
      danger: true,
      onConfirm: async () => {
        try {
          const res = await fetch(`/api/friends/${encodeURIComponent(friendCode)}`, { method: 'DELETE' });
          if (res.ok) {
            const data = await res.json();
            this.leaderboard = data.leaderboard;
            this.renderFriendsView();
            this.showToast('Friend removed', 'info');
          }
        } catch {
          this.showToast('Failed to remove friend', 'error');
        }
      }
    });
  },

  async loadRules() {
    try {
      const res = await fetch('/api/rules', { cache: 'no-store' });
      if (!res.ok) return;
      this.rules = await res.json();
      this.renderRulesTable();
    } catch {
      this.showToast('Failed to load rules', 'error');
    }
  },

  renderRulesTable() {
    const tbody = document.getElementById('rulesTableBody');
    if (this.rules.length === 0) {
      tbody.innerHTML = `<tr><td colspan="4" style="text-align: center; color: var(--ink-muted); padding: 28px;">No rules configured.</td></tr>`;
      return;
    }

    tbody.innerHTML = this.rules.map(r => `
      <tr>
        <td class="font-mono-num" style="color: var(--ink);">${this.escapeHtml(r.processName)}</td>
        <td><span class="badge" style="color: ${this.getCategoryColor(r.category)};">${this.escapeHtml(r.category)}</span></td>
        <td class="font-mono-num">${r.titleKeyword ? this.escapeHtml(r.titleKeyword) : '<span style="color: var(--ink-muted);">Any</span>'}</td>
        <td style="text-align: right;">
          <button type="button" class="btn-danger btn-sm" onclick="app.deleteRule(${r.id})">Delete</button>
        </td>
      </tr>
    `).join('');
  },

  openAddRuleModal() {
    document.getElementById('ruleProcessInput').value = '';
    document.getElementById('ruleKeywordInput').value = '';
    document.getElementById('ruleCategorySelect').value = 'Art3D';
    document.getElementById('addRuleModal').style.display = 'flex';
  },

  fillRulePreset(exe, category) {
    document.getElementById('ruleProcessInput').value = exe;
    document.getElementById('ruleCategorySelect').value = category;
  },

  async saveNewRule() {
    const processName = document.getElementById('ruleProcessInput').value.trim();
    const category = document.getElementById('ruleCategorySelect').value;
    const titleKeyword = document.getElementById('ruleKeywordInput').value.trim();

    if (!processName) {
      this.showToast('Enter an executable name', 'error');
      return;
    }

    try {
      const res = await fetch('/api/rules', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ processName, category, titleKeyword: titleKeyword || null })
      });
      if (res.ok) {
        this.closeModal('addRuleModal');
        this.loadRules();
        this.showToast('Rule added', 'success');
      }
    } catch {
      this.showToast('Failed to add rule', 'error');
    }
  },

  deleteRule(id) {
    this.openConfirmModal({
      title: 'Delete rule?',
      message: 'Remove this app tracking rule?',
      confirmText: 'Delete',
      danger: true,
      onConfirm: async () => {
        try {
          const res = await fetch(`/api/rules/${id}`, { method: 'DELETE' });
          if (res.ok) {
            this.loadRules();
            this.showToast('Rule deleted', 'success');
          }
        } catch {
          this.showToast('Failed to delete rule', 'error');
        }
      }
    });
  },

  async loadSettings() {
    try {
      const res = await fetch('/api/settings', { cache: 'no-store' });
      if (!res.ok) return;
      this.settings = await res.json();

      const idleRange = document.getElementById('idleTimeoutRange');
      const browserFilter = document.getElementById('browserFilterCheck');
      const startWindows = document.getElementById('startWithWindowsCheck');
      const displayName = document.getElementById('settingsDisplayNameInput');

      if (idleRange) {
        const mins = Math.round((this.settings.idleThresholdSeconds || 300) / 60);
        idleRange.value = mins;
        this.syncIdleRange(mins);
      }
      if (browserFilter) browserFilter.checked = !!this.settings.browserKeywordFilterEnabled;
      if (startWindows) startWindows.checked = !!this.settings.startWithWindows;
      if (displayName) displayName.value = this.settings.displayName || '';
    } catch { }
  },

  syncIdleRange(val) {
    document.getElementById('idleRangeDisplay').textContent = `${val} min`;
  },

  async saveSettings(e) {
    e.preventDefault();
    const mins = parseInt(document.getElementById('idleTimeoutRange').value);
    const browserKeywordFilterEnabled = document.getElementById('browserFilterCheck').checked;
    const startWithWindows = document.getElementById('startWithWindowsCheck').checked;
    const displayName = document.getElementById('settingsDisplayNameInput')?.value?.trim();

    try {
      const res = await fetch('/api/settings', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          idleThresholdSeconds: mins * 60,
          browserKeywordFilterEnabled,
          startWithWindows,
          displayName
        })
      });
      if (res.ok) {
        this.settings = await res.json();
        await this.loadGamification();
        this.showToast('Settings saved', 'success');
      }
    } catch {
      this.showToast('Failed to save settings', 'error');
    }
  },

  async loadUpdateStatus() {
    try {
      const res = await fetch('/api/updates/status', { cache: 'no-store' });
      if (!res.ok) return;
      this.updateStatus = await res.json();
      this.renderUpdateUi();

      if (this.updateStatus.isInstalling && !this.updatePollTimer) {
        this.updatePollTimer = setInterval(() => this.loadUpdateStatus(), 800);
      } else if (!this.updateStatus.isInstalling && this.updatePollTimer) {
        clearInterval(this.updatePollTimer);
        this.updatePollTimer = null;
      }
    } catch { }
  },

  async checkForUpdates(showFeedback = false) {
    const btn = document.getElementById('checkUpdatesBtn');
    if (btn) {
      btn.disabled = true;
      btn.textContent = 'Checking…';
    }
    try {
      const res = await fetch('/api/updates/check', { method: 'POST' });
      if (res.ok) {
        this.updateStatus = await res.json();
        this.dismissedUpdateVersion = null;
        this.renderUpdateUi();
        if (showFeedback) {
          if (!this.updateStatus.configured) {
            this.showToast('Update repository not configured yet', 'info');
          } else if (this.updateStatus.error) {
            this.showToast(this.updateStatus.error, 'error');
          } else if (this.updateStatus.updateAvailable) {
            this.showToast(`TickRate v${this.updateStatus.latestVersion} available`, 'success');
          } else {
            this.showToast('You are on the latest version', 'success');
          }
        }
      }
    } catch {
      if (showFeedback) this.showToast('Failed to check for updates', 'error');
    } finally {
      if (btn) {
        btn.disabled = false;
        btn.textContent = 'Check for updates';
      }
    }
  },

  async installUpdate() {
    try {
      const res = await fetch('/api/updates/install', { method: 'POST' });
      const data = await res.json();
      if (res.ok) {
        this.updateStatus = data.status;
        this.renderUpdateUi();
        if (!this.updatePollTimer) {
          this.updatePollTimer = setInterval(() => this.loadUpdateStatus(), 700);
        }
        this.showToast('Downloading update…', 'info');
      } else {
        this.showToast(data.error || 'Could not start update', 'error');
      }
    } catch {
      this.showToast('Failed to start update', 'error');
    }
  },

  dismissUpdateBanner() {
    if (this.updateStatus?.latestVersion) {
      this.dismissedUpdateVersion = this.updateStatus.latestVersion;
    }
    const banner = document.getElementById('updateBanner');
    if (banner) banner.style.display = 'none';
  },

  renderUpdateUi() {
    const u = this.updateStatus;
    if (!u) return;

    const currentEl = document.getElementById('settingsCurrentVersion');
    const badgeEl = document.getElementById('settingsUpdateBadge');
    const descEl = document.getElementById('settingsUpdateDesc');
    const installSettingsBtn = document.getElementById('settingsInstallUpdateBtn');
    const progressWrap = document.getElementById('settingsUpdateProgressWrap');
    const progressFill = document.getElementById('settingsUpdateProgressFill');
    const progressText = document.getElementById('settingsUpdateProgressText');

    if (currentEl) currentEl.textContent = `v${u.currentVersion}`;

    const sizeMb = u.assetSizeBytes > 0 ? `${(u.assetSizeBytes / (1024 * 1024)).toFixed(1)} MB` : '';

    if (badgeEl && descEl) {
      if (!u.configured) {
        badgeEl.textContent = 'Not linked';
        badgeEl.style.color = 'var(--ink-muted)';
        descEl.textContent = 'Waiting for GitHub Releases repository to be linked in UpdateService.cs. Your local data stays safe across updates.';
      } else if (u.isInstalling) {
        const stageLabel = u.installStage === 'verifying'
          ? 'Verifying checksum…'
          : u.installStage === 'restarting'
            ? 'Swapping & restarting…'
            : `Downloading… ${u.downloadProgressPercent}%`;
        badgeEl.textContent = stageLabel;
        badgeEl.style.color = 'var(--accent)';
        descEl.textContent = `Installing TickRate v${u.latestVersion || ''}. TickRate will restart automatically once verified.`;
      } else if (u.error) {
        badgeEl.textContent = 'Error';
        badgeEl.style.color = 'var(--bad)';
        descEl.textContent = u.error;
      } else if (u.updateAvailable) {
        badgeEl.textContent = `v${u.latestVersion} ready`;
        badgeEl.style.color = 'var(--accent)';
        descEl.textContent = `A new version (v${u.latestVersion}${sizeMb ? ` · ${sizeMb}` : ''}) is ready. Updates verify SHA-256 and keep all your data intact.`;
      } else {
        badgeEl.textContent = 'Up to date';
        badgeEl.style.color = 'var(--good)';
        const checkedStr = u.lastCheckedAtUtc ? ` Last checked ${this.formatRelativeTime(u.lastCheckedAtUtc)}.` : '';
        descEl.textContent = `You are running the latest release from ${u.repo}.${checkedStr}`;
      }
    }

    if (installSettingsBtn) {
      installSettingsBtn.style.display = u.updateAvailable && !u.isInstalling ? 'inline-flex' : 'none';
      if (u.updateAvailable) {
        installSettingsBtn.textContent = sizeMb ? `Update & restart (${sizeMb})` : 'Update & restart';
      }
    }

    if (progressWrap && progressFill && progressText) {
      progressWrap.style.display = u.isInstalling ? 'flex' : 'none';
      progressFill.style.width = `${u.downloadProgressPercent || 0}%`;
      progressText.textContent = u.installStage === 'verifying'
        ? 'Verifying…'
        : u.installStage === 'restarting'
          ? 'Restarting…'
          : `${u.downloadProgressPercent || 0}%`;
    }

    const banner = document.getElementById('updateBanner');
    const bannerTitle = document.getElementById('updateBannerTitle');
    const bannerSub = document.getElementById('updateBannerSub');
    const bannerBtn = document.getElementById('updateInstallBtn');
    const dismissBtn = document.getElementById('updateDismissBtn');

    if (banner) {
      const shouldShow = u.updateAvailable && (u.isInstalling || this.dismissedUpdateVersion !== u.latestVersion);
      banner.style.display = shouldShow ? 'flex' : 'none';

      if (shouldShow && bannerTitle && bannerSub && bannerBtn && dismissBtn) {
        if (u.isInstalling) {
          bannerTitle.textContent = u.installStage === 'verifying'
            ? `Verifying TickRate v${u.latestVersion}…`
            : u.installStage === 'restarting'
              ? 'Restarting TickRate…'
              : `Downloading TickRate v${u.latestVersion}…`;
          bannerSub.textContent = u.installStage === 'downloading' ? `${u.downloadProgressPercent}%` : '';
          bannerBtn.disabled = true;
          bannerBtn.textContent = u.installStage === 'restarting' ? 'Restarting' : 'Installing…';
          dismissBtn.style.display = 'none';
        } else {
          bannerTitle.textContent = `TickRate v${u.latestVersion} is ready`;
          bannerSub.textContent = sizeMb ? `${sizeMb} · replaces current exe` : 'Replaces current exe';
          bannerBtn.disabled = false;
          bannerBtn.textContent = 'Update & restart';
          dismissBtn.style.display = 'inline-flex';
        }
      }
    }
  },

  pendingConfirmAction: null,

  openConfirmModal({ title, message, confirmText = 'Confirm', danger = true, onConfirm }) {
    document.getElementById('confirmModalTitle').textContent = title || 'Confirm';
    document.getElementById('confirmModalMessage').textContent = message || '';
    const btn = document.getElementById('confirmModalConfirmBtn');
    btn.textContent = confirmText;
    btn.className = danger ? 'btn-danger' : 'btn-ink';
    this.pendingConfirmAction = onConfirm || null;
    document.getElementById('confirmModal').style.display = 'flex';
  },

  async submitConfirmModal() {
    const fn = this.pendingConfirmAction;
    this.pendingConfirmAction = null;
    this.closeModal('confirmModal');
    if (typeof fn === 'function') {
      await fn();
    }
  },

  closeModal(modalId) {
    document.getElementById(modalId).style.display = 'none';
    if (modalId === 'confirmModal') {
      this.pendingConfirmAction = null;
    }
  },

  showToast(message, type = 'info') {
    const container = document.getElementById('toastContainer');
    const toast = document.createElement('div');
    toast.className = `toast toast-${type}`;
    toast.textContent = message;
    container.appendChild(toast);

    setTimeout(() => {
      toast.style.opacity = '0';
      toast.style.transition = 'opacity 0.25s ease';
      setTimeout(() => toast.remove(), 250);
    }, 3000);
  },

  formatHoursMinutes(seconds) {
    if (!seconds || seconds <= 0) return '0h 00m';
    const h = Math.floor(seconds / 3600);
    const m = Math.floor((seconds % 3600) / 60);
    return `${h}h ${m.toString().padStart(2, '0')}m`;
  },

  formatDurationHms(seconds) {
    if (!seconds || seconds <= 0) return '00:00:00';
    const h = Math.floor(seconds / 3600);
    const m = Math.floor((seconds % 3600) / 60);
    const s = Math.floor(seconds % 60);
    return `${h.toString().padStart(2, '0')}:${m.toString().padStart(2, '0')}:${s.toString().padStart(2, '0')}`;
  },

  formatRelativeTime(isoString) {
    if (!isoString) return 'never';
    const date = new Date(isoString);
    const diffSec = Math.floor((Date.now() - date.getTime()) / 1000);

    if (diffSec < 60) return 'just now';
    if (diffSec < 3600) return `${Math.floor(diffSec / 60)}m ago`;
    if (diffSec < 86400) return `${Math.floor(diffSec / 3600)}h ago`;
    if (diffSec < 604800) return `${Math.floor(diffSec / 86400)}d ago`;
    return date.toLocaleDateString();
  },

  escapeHtml(str) {
    if (!str) return '';
    return str
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;')
      .replace(/'/g, '&#039;');
  }
};

document.addEventListener('DOMContentLoaded', () => {
  app.init();
});
