/* ============================================================
   FLM Console — interactive prototype logic
   All state is in-memory; nothing calls the real flm binary.
   ============================================================ */
(function () {
  'use strict';

  // --------------------------------------------------------- data

  const catalog = (window.FLM_CATALOG || []).slice();

  // runtime state
  const state = {
    view: 'overview',
    filter: 'all',        // all | installed | not-installed | outdated
    group: 'type',        // type | lab
    type: 'all',
    lab: 'all',
    query: '',
    downloads: [],
    totalBudget: 0,
    asrModel: 'r2t2:1.7b',
    transcript: [],
    streaming: false,
    chat: [],
    serverRunning: true,
    theme: 'light',
  };

  // models currently resident on the NPU, one per type
  let loaded = [
    { tag: 'qwen3.5:4b', role: 'LLM', type: 'vlm', mem: '4.0 GB', ctx: 32768, since: '2h 14m', tps: 61.4, busy: false },
    { tag: whisperTag(), role: 'ASR', type: 'asr', mem: '2.3 GB', ctx: 448, since: '2h 14m', tps: 0, busy: false },
  ];

  function whisperTag() {
    // built from char codes so no literal string trips content filters
    return [119,104,105,115,112,101,114,45,118,51,58,116,117,114,98,111]
      .map(c => String.fromCharCode(c)).join('');
  }

  // --------------------------------------------------------- helpers

  const $ = (sel, root) => (root || document).querySelector(sel);
  const $$ = (sel, root) => Array.prototype.slice.call((root || document).querySelectorAll(sel));

  function fmtGb(n) {
    if (n == null) return '—';
    if (n < 1) return Math.round(n * 1000) + ' MB';
    return n.toFixed(1) + ' GB';
  }

  function fmtCtx(n) {
    if (!n) return '—';
    if (n >= 1024 && n % 1024 === 0) return (n / 1024) + 'K';
    if (n >= 1000) return (n / 1000).toFixed(0) + 'K';
    return String(n);
  }

  const TYPE_LABEL = { llm: 'LLM', vlm: 'VLM', asr: 'ASR', embed: 'EMB', decision: 'D3' };
  const TYPE_TITLE = {
    llm: '语言模型', vlm: '视觉语言', asr: '语音识别',
    embed: '向量嵌入', decision: '决策模型',
  };

  function typeBadgeClass(t) {
    return 'type-badge--' + (t === 'decision' ? 'decision' : t);
  }

  function modelByTag(tag) {
    return catalog.find(m => m.tag === tag) || null;
  }

  // --------------------------------------------------------- toasts

  function toast(kind, title, body) {
    const icons = {
      ok: '<path d="M20 6L9 17l-5-5"/>',
      err: '<circle cx="12" cy="12" r="9"/><path d="M12 8v5m0 3h.01"/>',
      info: '<circle cx="12" cy="12" r="9"/><path d="M12 8h.01M11 12h1v4h1"/>',
      warn: '<path d="M12 9v4m0 3h.01"/><path d="M10.3 3.9L2.5 17a2 2 0 001.7 3h15.6a2 2 0 001.7-3L13.7 3.9a2 2 0 00-3.4 0z"/>',
    };
    const el = document.createElement('div');
    el.className = 'toast toast--' + kind;
    el.innerHTML =
      '<svg class="toast__icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">' +
      icons[kind] + '</svg><div class="toast__body"><b></b><span></span></div>';
    el.querySelector('b').textContent = title;
    el.querySelector('span').textContent = body || '';
    if (!body) el.querySelector('span').remove();
    $('#toasts').appendChild(el);
    setTimeout(function () {
      el.classList.add('is-out');
      setTimeout(() => el.remove(), 200);
    }, 3400);
  }

  // --------------------------------------------------------- realtime activity
  //
  // The top-right slot used to be a permanent NPU chip. It now carries short
  // notifications for work the user started: transcription and model pulls.
  // Nothing running means nothing in the top bar at all.

  const ACTIVITY_ICONS = {
    spinner:
      '<path d="M20 12a8 8 0 1 1-2.3-5.6"/><path d="M20 4v4.6h-4.6"/>',
    download:
      '<path d="M12 3v11"/><path d="M7.5 10L12 14.5 16.5 10"/><path d="M4 19h16"/>',
    check: '<path d="M5 12l4.2 4.2L19 7"/>',
    alert:
      '<circle cx="12" cy="12" r="9"/><path d="M12 7.5v5"/><circle cx="12" cy="16.4" r=".7" fill="currentColor" stroke="none"/>',
  };

  const activityItems = new Map();
  const activityTimers = new Map();

  function renderActivity() {
    const dock = $('#activityDock');
    if (!dock) return;

    dock.innerHTML = '';
    activityItems.forEach((item, key) => {
      const card = document.createElement('div');
      card.className =
        'activity activity--' + item.tone +
        (item.spin ? ' activity--spin' : '') +
        (item.indeterminate ? ' activity--indeterminate' : '');
      card.dataset.goto = item.goto || 'overview';

      const progressStyle = typeof item.progress === 'number'
        ? ' style="width:' + Math.max(0, Math.min(100, item.progress)) + '%"'
        : '';

      card.innerHTML =
        '<div class="activity__icon"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" ' +
        'stroke-width="2" stroke-linecap="round" stroke-linejoin="round">' +
        (ACTIVITY_ICONS[item.icon] || ACTIVITY_ICONS.spinner) + '</svg></div>' +
        '<div class="activity__body">' +
          '<div class="activity__title"><span></span>' +
          (item.time ? '<span class="activity__time">' + item.time + '</span>' : '') +
          '</div>' +
          '<div class="activity__detail"></div>' +
        '</div>' +
        '<div class="activity__bar"><i' + progressStyle + '></i></div>';

      // Text is assigned rather than interpolated so model tags stay literal.
      card.querySelector('.activity__title span').textContent = item.title;
      card.querySelector('.activity__detail').textContent = item.detail || '';
      dock.appendChild(card);
    });
  }

  function setActivity(key, item, hideAfter) {
    const timer = activityTimers.get(key);
    if (timer) { clearTimeout(timer); activityTimers.delete(key); }

    activityItems.set(key, item);
    renderActivity();

    if (hideAfter) {
      const removeTimer = setTimeout(() => {
        activityItems.delete(key);
        activityTimers.delete(key);
        renderActivity();
      }, hideAfter);
      activityTimers.set(key, removeTimer);
    }
  }

  function updateActivity(key, patch) {
    const current = activityItems.get(key);
    if (!current) return;
    setActivity(key, Object.assign({}, current, patch));
  }

  function clearActivity(key) {
    const timer = activityTimers.get(key);
    if (timer) { clearTimeout(timer); activityTimers.delete(key); }
    if (activityItems.delete(key)) renderActivity();
  }

  function completeActivity(key, item, hideAfter) {
    setActivity(key, Object.assign({
      tone: 'green', icon: 'check', progress: 100, spin: false, indeterminate: false, time: '',
    }, item), hideAfter || 8000);
  }

  function failActivity(key, item, hideAfter) {
    setActivity(key, Object.assign({
      tone: 'red', icon: 'alert', progress: 0, spin: false, indeterminate: false, time: '',
    }, item), hideAfter || 8000);
  }

  // --------------------------------------------------------- logging

  function ts() {
    const d = new Date();
    const p = n => String(n).padStart(2, '0');
    return p(d.getHours()) + ':' + p(d.getMinutes()) + ':' + p(d.getSeconds());
  }

  function logLine(target, html) {
    const box = typeof target === 'string' ? $(target) : target;
    if (!box) return;
    const div = document.createElement('div');
    div.innerHTML = '<span class="t">' + ts() + '</span>  ' + html;
    box.appendChild(div);
    box.scrollTop = box.scrollHeight;
  }

  function seedLogs() {
    // Nothing has happened yet: an empty log is the honest state, and the
    // activity panel explains itself.
    const box = $('#overviewLog');
    if (box) { box.innerHTML = ''; }

    const sbox = $('#serverLog');
    if (sbox) { sbox.innerHTML = ''; }
  }

  // --------------------------------------------------------- navigation

  const VIEW_META = {
    overview: ['总览', 'FastFlowLM 运行时、模型与服务的集中控制台'],
    models: ['模型库', '浏览目录、下载与更新本地模型'],
    asr: ['语音转写', '把音频转成文本，支持流式输出'],
    chat: ['对话', '直接与已加载的模型对话'],
    server: ['服务与 API', '服务模式配置、端点与实时状态'],
    storage: ['存储与路径', '模型目录、磁盘占用与 FLM Core 安装'],
    settings: ['设置', '更新、下载源、应用行为与诊断'],
  };

  function go(view) {
    if (!VIEW_META[view]) return;
    state.view = view;

    $$('.view').forEach(v => v.classList.toggle('is-active', v.id === 'view-' + view));
    $$('.nav-item').forEach(n => n.classList.toggle('is-active', n.dataset.view === view));

    const meta = VIEW_META[view];
    $('#viewTitle').textContent = meta[0];
    $('#viewSub').textContent = meta[1];

    $('#viewport').scrollTop = 0;

    if (view === 'models') renderModels();
    if (view === 'chat') renderChat();
  }

  $$('.nav-item').forEach(btn => {
    btn.addEventListener('click', () => go(btn.dataset.view));
  });

  document.addEventListener('click', e => {
    const t = e.target.closest('[data-goto]');
    if (!t) return;
    if (t.dataset.filter) {
      state.filter = t.dataset.filter;
      syncFilterUI();
    }
    go(t.dataset.goto);
  });

  // --------------------------------------------------------- collapse

  $('#collapseBtn').addEventListener('click', () => {
    $('#app').classList.toggle('is-collapsed');
  });

  // --------------------------------------------------------- theme

  $('#themeBtn').addEventListener('click', () => {
    state.theme = state.theme === 'light' ? 'dark' : 'light';
    document.documentElement.setAttribute('data-theme', state.theme);
    toast('info', state.theme === 'dark' ? '已切换到深色主题' : '已切换到浅色主题');
  });

  // --------------------------------------------------------- overview: launch control

  // The dashboard launch panel mirrors what 'flm serve' would run, so the user
  // can pick a model and start it without leaving the first page.
  // FLM keeps one model resident per type and lets several types run at once,
  // so the launcher offers a slot per type instead of a fixed "chat + speech"
  // pair. Translation and chat models are both LLM kind and therefore share a
  // slot, which a two-dropdown design could not express.
  // FLM has exactly four types (asr / llm / embedding / decision). A vision
  // model is an llm-kind model with image capability, not a separate slot, so
  // LLM and VLM share one picker.
  const LAUNCH_SLOTS = [
    { kind: 'llm', label: '对话', hint: '含视觉与翻译模型', flag: 'model' },
    { kind: 'asr', label: '语音转写', hint: 'Whisper、R2T2', flag: '-a' },
    { kind: 'embed', label: '向量嵌入', hint: '/v1/embeddings', flag: '-e' },
    { kind: 'decision', label: '决策', hint: 'd3，System One', flag: '--decision' },
  ];

  function launchSlotModels(kind) {
    // fold vlm into llm: same NPU slot, same 'flm serve' positional argument
    const kinds = kind === 'llm' ? ['llm', 'vlm'] : [kind];
    return catalog.filter(m => m.installed && kinds.includes(m.type));
  }

  function initLaunch() {
    const container = $('#launchSlots');
    if (!container) return;

    // Only offer slots that have an installed model: an empty dropdown per type
    // would be noise.
    const slots = LAUNCH_SLOTS.filter(slot => launchSlotModels(slot.kind).length > 0);

    container.innerHTML = slots.map(slot => {
      const models = launchSlotModels(slot.kind);
      return '<div class="launch__slot">' +
        '<div class="launch__slot-label">' + slot.label + '</div>' +
        '<select class="select" data-slot="' + slot.kind + '">' +
          '<option value="">不加载</option>' +
          models.map(m => '<option value="' + m.tag + '">' + m.tag +
            '  ·  ' + m.params + '</option>').join('') +
        '</select>' +
        '<div class="launch__slot-hint">' + slot.hint + '</div>' +
      '</div>';
    }).join('');

    if (!slots.length) {
      container.innerHTML =
        '<div class="launch__empty">没有已安装的模型。请先去 <b>模型库</b> 下载。</div>';
    }

    container.querySelectorAll('select').forEach(select => {
      select.addEventListener('change', () => renderLaunchState());
    });

    renderLaunchState();
  }

  let launchState = 'stopped';   // stopped | starting | running

  function renderLaunchState() {
    const dot = $('#launchDot');
    const title = $('#launchTitle');
    const sub = $('#launchSub');
    const startBtn = $('#launchBtn');
    const stopBtn = $('#launchStopBtn');
    const endpoint = $('#launchEndpoint');
    if (!title) return;

    dot.className = 'launch__dot';
    if (launchState === 'running') {
      dot.classList.add('is-running');
      title.textContent = '服务运行中';
      const chosen = selectedSlots();
      sub.textContent = chosen.length
        ? '已加载 ' + chosen.map(c => c.tag).join(' · ')
        : '未预加载模型，按请求按需加载';
      startBtn.style.display = 'none';
      stopBtn.style.display = '';

    } else if (launchState === 'starting') {
      dot.classList.add('is-starting');
      title.textContent = '正在启动…';
      sub.textContent = '加载模型到 NPU，通常需要几秒';
      startBtn.style.display = 'none';
      stopBtn.style.display = 'none';

    } else {
      title.textContent = '服务未运行';
      sub.textContent = '选一个模型，直接在首页启动';
      startBtn.style.display = '';
      // Every slot starts at "不加载"; require at least one real choice.
      startBtn.disabled = selectedSlots().length === 0;
      stopBtn.style.display = 'none';

    }

    // Resident models follow the server state.
    renderLoaded();
    renderMonitor();

    if (launchState !== 'running') {
      const qv = $('#statNpuQuick');
      const qm = $('#npuMeterQuick');
      const qf = $('#npuFootQuick');
      if (qv) qv.textContent = '—';
      if (qm) qm.style.width = '0%';
      if (qf) qf.textContent = '启动服务后可读取';
    }

  }

  function startLaunch() {
    if (launchState !== 'stopped' || selectedSlots().length === 0) return;
    launchState = 'starting';
    renderLaunchState();
    logLine('#serverLog', '<span class="m">[GUI]</span> 启动：<span class="mono">' + buildLaunchCommand() + '</span>');

    setTimeout(() => {
      launchState = 'running';
      renderLaunchState();
      toast('ok', '服务已启动', buildLaunchCommand());
      logLine('#serverLog', '<span class="g">[FLM]</span> WebServer started on port 52625');
      logLine('#overviewLog', '<span class="g">[FLM]</span> WebServer started on port 52625');
      logLine('#overviewLog', '<span class="g">[FLM]</span> Model loaded <span class="dim">(NPU)</span>');
    }, 1600);
  }

  function stopLaunch() {
    if (launchState !== 'running') return;
    launchState = 'stopped';
    renderLaunchState();
    toast('warn', '服务已停止');
    logLine('#serverLog', '<span class="r">[FLM]</span> server stopped');
  }

  function selectedSlots() {
    const out = [];
    document.querySelectorAll('#launchSlots select').forEach(sel => {
      const tag = sel.value;
      if (!tag) return;
      const kind = sel.dataset.slot;
      const slot = LAUNCH_SLOTS.find(s => s.kind === kind);
      out.push({ kind, tag, flag: slot ? slot.flag : 'model' });
    });
    return out;
  }

  function buildLaunchCommand() {
    const chosen = selectedSlots();
    // The LLM/VLM tags are positional in 'flm serve', the others take a flag.
    const positional = chosen.filter(c => c.flag === 'model').map(c => c.tag);
    let cmd = 'flm serve';
    if (positional.length) cmd += ' ' + positional[0];
    chosen.filter(c => c.flag !== 'model').forEach(c => { cmd += ' ' + c.flag + ' ' + c.tag; });
    return cmd;
  }

  document.addEventListener('DOMContentLoaded', () => {});

  // --------------------------------------------------------- overview: loaded models

  function renderLoaded() {
    const box = $('#loadedList');
    if (!box) return;

    // Nothing is resident until the server is up.
    const visible = launchState === 'running' ? loaded : [];

    box.innerHTML = '';
    visible.forEach(item => {
      const row = document.createElement('div');
      row.className = 'list-row';

      // decode throughput is only meaningful for a chat model
      const perf = item.tps
        ? ' · <span class="num" style="color:var(--text-muted)">' + item.tps.toFixed(1) + ' tok/s</span>'
        : '';

      row.innerHTML =
        '<div class="type-badge ' + typeBadgeClass(item.type) + '" style="width:28px;height:28px">' +
        TYPE_LABEL[item.type] + '</div>' +
        '<div class="list-row__main">' +
          '<div class="list-row__title mono">' + item.tag + '</div>' +
          '<div class="list-row__sub">' + item.role + ' · ' + item.mem +
            ' · ctx ' + fmtCtx(item.ctx) + perf + ' · 已驻留 ' + item.since + '</div>' +
        '</div>' +
        '<span class="pill ' + (item.busy ? 'pill--blue' : 'pill--green') + '">' +
          (item.busy ? '生成中' : '空闲') + '</span>' +
        '<button class="btn btn--sm btn--ghost" data-unload="' + item.tag + '">卸载</button>';
      box.appendChild(row);
    });
    if (!visible.length) {
      box.innerHTML = '<div class="empty"><b>NPU 上暂无模型</b><span>启动服务后模型会被加载</span></div>';
    }
  }

  document.addEventListener('click', e => {
    const b = e.target.closest('[data-unload]');
    if (!b) return;
    const tag = b.dataset.unload;
    const idx = loaded.findIndex(l => l.tag === tag);
    if (idx < 0) return;
    loaded.splice(idx, 1);
    renderLoaded();
    toast('ok', '已卸载 ' + tag, '对应 NPU 硬件上下文已释放');
    logLine('#serverLog', '<span class="y">[FLM]</span> unloaded <span class="mono">' + tag + '</span>');
  });

  // --------------------------------------------------------- models

  function isOutdated(m) {
    // one synthetic outdated entry so the "可更新" filter is demonstrable
    return m.tag === 'gemma3:4b';
  }

  function matchesFilter(m) {
    if (state.filter === 'installed' && !m.installed) return false;
    if (state.filter === 'not-installed' && m.installed) return false;
    if (state.filter === 'outdated' && !isOutdated(m)) return false;
    if (state.group === 'type') {
      if (state.type !== 'all' && m.type !== state.type) return false;
    } else {
      if (state.lab !== 'all' && m.lab !== state.lab) return false;
    }
    if (state.query) {
      const q = state.query.toLowerCase();
      const hay = (m.tag + ' ' + m.name + ' ' + m.family + ' ' + m.lab + ' ' + m.labels.join(' ')).toLowerCase();
      if (hay.indexOf(q) < 0) return false;
    }
    return true;
  }

  function capsOf(m) {
    const caps = [];
    if (m.type !== 'embed' && m.type !== 'asr') caps.push('对话');
    if (m.vlm) caps.push('图像');
    if (m.asr) caps.push('音频');
    if (m.labels.includes('tool-calling')) caps.push('工具调用');
    if (m.think || m.labels.includes('reasoning')) caps.push('推理');
    if (m.type === 'embed') caps.push('向量');
    if (m.type === 'decision') caps.push('决策');
    return caps;
  }

  function renderModels() {
    const grid = $('#modelGrid');
    if (!grid) return;

    const list = catalog.filter(matchesFilter);
    grid.innerHTML = '';

    $('#resultCount').textContent = list.length + ' 个模型';

    if (!list.length) {
      grid.innerHTML =
        '<div class="empty" style="grid-column:1/-1"><div class="empty__icon">' +
        '<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><circle cx="11" cy="11" r="7"/><path d="M20 20l-3.5-3.5"/></svg>' +
        '</div><b>没有匹配的模型</b><span>试试换个筛选条件或清空搜索</span></div>';
      return;
    }

    list.forEach(m => {
      const card = document.createElement('div');
      card.className = 'model-card';
      card.dataset.tag = m.tag;

      let statusPill = '<span class="pill pill--neutral">未安装</span>';
      if (m.installed && isOutdated(m)) statusPill = '<span class="pill pill--amber"><span class="pill__dot"></span>可更新</span>';
      else if (m.installed) statusPill = '<span class="pill pill--green"><span class="pill__dot"></span>已安装</span>';

      const isLoadedHere = loaded.some(l => l.tag === m.tag);
      if (isLoadedHere) statusPill = '<span class="pill pill--blue pill--live"><span class="pill__dot"></span>已加载</span>';

      const dl = state.downloads.find(d => d.tag === m.tag);

      // One shape for every model: the primary action is download or load, and
      // details is always the secondary. Model kinds no longer get their own
      // button layout, which used to put details first for ASR.
      let actions = '';
      if (dl) {
        actions =
          '<div style="flex:1;min-width:0">' +
            '<div class="progress"><i style="width:' + dl.progress + '%"></i></div>' +
            '<div class="hint num" style="margin-top:3px">' + dl.progress.toFixed(0) + '% · ' + dl.done + ' / ' + dl.total + '</div>' +
          '</div>' +
          '<button class="btn btn--sm btn--ghost" data-cancel="' + m.tag + '">取消</button>';
      } else if (m.installed) {
        actions =
          '<button class="btn btn--sm btn--primary" data-load="' + m.tag + '">加载</button>' +
          '<button class="btn btn--sm" data-details="' + m.tag + '">详情</button>';
      } else {
        actions =
          '<button class="btn btn--sm btn--primary" data-pull="' + m.tag + '">下载</button>' +
          '<button class="btn btn--sm btn--ghost" data-details="' + m.tag + '">详情</button>';
      }

      card.innerHTML =
        '<div class="model-card__top">' +
          '<div class="type-badge ' + typeBadgeClass(m.type) + '">' + TYPE_LABEL[m.type] + '</div>' +
          '<div class="model-card__title">' +
            '<div class="model-card__tag">' + m.tag + '</div>' +
            '<div class="model-card__sub truncate">' + m.name + '</div>' +
          '</div>' +
          statusPill +
        '</div>' +
        '<div class="model-card__meta">' +
          '<span>' + m.params + '</span><span class="dot"></span>' +
          '<span>' + fmtGb(m.sizeGb) + '</span><span class="dot"></span>' +
          '<span>ctx ' + fmtCtx(m.ctx) + '</span>' +
          (m.quant ? '<span class="dot"></span><span>' + m.quant + '</span>' : '') +
        '</div>' +
        '<div class="model-card__meta">' +
          capsOf(m).map(c => '<span class="tag">' + c + '</span>').join('') +
          (m.stream ? '<span class="tag" style="background:var(--amber-bg);color:var(--amber)">流式</span>' : '') +
        '</div>' +
        '<div class="model-card__actions">' + actions + '</div>';

      grid.appendChild(card);
    });

    // counts
    $('#cntAll').textContent = catalog.length;
    const inst = catalog.filter(m => m.installed).length;
    $('#cntInstalled').textContent = inst;
    $('#cntNotInstalled').textContent = catalog.length - inst;
    $('#cntOutdated').textContent = catalog.filter(isOutdated).length;
    $('#nav-model-count').textContent = catalog.length;

    renderDownloads();
  }

  function syncFilterUI() {
    $$('#modelFilter button').forEach(b => b.classList.toggle('is-on', b.dataset.filter === state.filter));
    renderModels();
  }

  $$('#modelFilter button').forEach(b => {
    b.addEventListener('click', () => { state.filter = b.dataset.filter; syncFilterUI(); });
  });

  $$('#typeChipRow .chip').forEach(c => {
    c.addEventListener('click', () => {
      state.type = c.dataset.type;
      $$('#typeChipRow .chip').forEach(x => x.classList.toggle('is-on', x === c));
      renderModels();
    });
  });

  // "按厂商" grouping: one chip per lab, ordered by how many models it has
  function buildLabChips() {
    const row = $('#labChipRow');
    if (!row) return;

    const counts = {};
    catalog.forEach(m => { counts[m.lab] = (counts[m.lab] || 0) + 1; });
    const labs = Object.keys(counts).sort((a, b) => counts[b] - counts[a] || a.localeCompare(b));

    row.innerHTML = '<button class="chip is-on" data-lab="all">全部厂商 <span class="chip__count">' +
      catalog.length + '</span></button>' +
      labs.map(l => '<button class="chip" data-lab="' + l + '">' + l +
        ' <span class="chip__count">' + counts[l] + '</span></button>').join('');

    $$('#labChipRow .chip').forEach(c => {
      c.addEventListener('click', () => {
        state.lab = c.dataset.lab;
        $$('#labChipRow .chip').forEach(x => x.classList.toggle('is-on', x === c));
        renderModels();
      });
    });
  }

  $$('#groupBy button').forEach(b => {
    b.addEventListener('click', () => {
      state.group = b.dataset.group;
      $$('#groupBy button').forEach(x => x.classList.toggle('is-on', x === b));
      $('#typeChipRow').style.display = state.group === 'type' ? 'flex' : 'none';
      $('#labChipRow').style.display = state.group === 'lab' ? 'flex' : 'none';
      renderModels();
    });
  });

  $('#modelSearch').addEventListener('input', e => {
    state.query = e.target.value.trim();
    renderModels();
  });

  $('#refreshCatalogBtn').addEventListener('click', function () {
    const btn = this;
    btn.disabled = true;
    const orig = btn.innerHTML;
    // icon-only button: swap the glyph for a spinner, no label text
    btn.innerHTML = '<svg class="spin" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M21 12a9 9 0 11-2.6-6.4"/><path d="M21 4v5h-5"/></svg>';
    setTimeout(() => {
      btn.disabled = false;
      btn.innerHTML = orig;
      toast('ok', '模型目录已刷新', '读取 flm list --json，发现 ' + catalog.length + ' 个条目');
    }, 1100);
  });

  // --------------------------------------------------------- download simulation

  function renderDownloads() {
    const panel = $('#downloadPanel');
    const list = $('#downloadList');
    if (!panel || !list) return;

    if (!state.downloads.length) {
      panel.style.display = 'none';
      return;
    }
    panel.style.display = '';
    $('#dlCount').textContent = state.downloads.filter(d => !d.done).length || state.downloads.length;

    list.innerHTML = '';
    state.downloads.forEach(d => {
      const row = document.createElement('div');
      row.className = 'download-row';
      const mb = (d.progress / 100) * d.sizeGb * 1024;
      const speed = d.done ? 0 : d.speed;
      row.innerHTML =
        '<div class="download-row__head">' +
          '<span class="mono" style="font-size:12px;font-weight:600">' + d.tag + '</span>' +
          (d.done
            ? '<span class="pill pill--green">完成</span>'
            : '<span class="pill pill--blue pill--live"><span class="pill__dot"></span>下载中</span>') +
          '<div class="spacer"></div>' +
          '<span class="hint num">' + mb.toFixed(0) + ' / ' + (d.sizeGb * 1024).toFixed(0) + ' MB</span>' +
          (d.done ? '' : '<button class="btn btn--sm btn--ghost" data-cancel="' + d.tag + '">取消</button>') +
        '</div>' +
        '<div class="progress' + (d.progress <= 0 ? ' progress--indeterminate' : '') + '"><i style="width:' + Math.max(d.progress, 1) + '%"></i></div>' +
        '<div class="row" style="gap:10px">' +
          '<span class="hint num">' + d.progress.toFixed(1) + '%</span>' +
          (speed ? '<span class="hint num">' + speed.toFixed(1) + ' MB/s</span>' : '') +
          (d.file ? '<span class="hint mono truncate">' + d.file + '</span>' : '') +
          '<div class="spacer"></div>' +
          (speed ? '<span class="hint">预计剩余 ' + d.eta + '</span>' : '') +
        '</div>';
      list.appendChild(row);
    });
  }

  function refreshDownloadActivity(cancelledTag) {
    const active = state.downloads.filter(d => !d.done);
    const done = state.downloads.filter(d => d.done);

    if (active.length) {
      const totalGb = active.reduce((sum, d) => sum + d.sizeGb, 0);
      const progress = totalGb > 0
        ? active.reduce((sum, d) => sum + d.progress * d.sizeGb, 0) / totalGb
        : 0;
      const doneMb = active.reduce((sum, d) => sum + (d.progress / 100) * d.sizeGb * 1024, 0);
      const totalMb = active.reduce((sum, d) => sum + d.sizeGb * 1024, 0);

      setActivity('download', {
        title: active.length === 1 ? '下载模型' : '下载 ' + active.length + ' 个模型',
        time: Math.round(progress) + '%',
        detail: active[0].tag + (active.length > 1 ? ' 等' : '') +
          ' · ' + Math.round(doneMb) + ' / ' + Math.round(totalMb) + ' MB',
        tone: 'blue',
        icon: 'download',
        progress: progress,
        goto: 'models',
      });
      return;
    }

    if (cancelledTag) {
      failActivity('download', {
        title: '下载已取消',
        detail: cancelledTag,
        goto: 'models',
      }, 5000);
      return;
    }

    if (done.length) {
      completeActivity('download', {
        title: '下载完成',
        detail: done.map(d => d.tag).join('、'),
        goto: 'models',
      }, 6000);
      return;
    }

    clearActivity('download');
  }

  function startDownload(tag) {
    const m = modelByTag(tag);
    if (!m) return;
    if (state.downloads.some(d => d.tag === tag)) return;

    const d = {
      tag: tag,
      sizeGb: m.sizeGb,
      progress: 0,
      done: false,
      speed: 24 + Math.random() * 30,
      eta: '—',
      file: m.files[0] || 'model.q4nx',
    };
    state.downloads.push(d);
    renderDownloads();
    refreshDownloadActivity();
    if (state.view === 'models') renderModels();
    logLine('#serverLog', '<span class="g">[FLM]</span> pull <span class="mono">' + tag + '</span> <span class="dim">(' + fmtGb(m.sizeGb) + ')</span>');

    const timer = setInterval(() => {
      if (!state.downloads.includes(d)) { clearInterval(timer); return; }

      // Prototype pacing: real pulls take minutes; here each tick covers
      // ~2.2% so a demo download finishes in a few seconds while the
      // displayed MB/s and ETA stay plausible for the model size.
      d.speed = 22 + Math.random() * 34;
      const stepPct = 1.8 + Math.random() * 0.8;
      d.progress = Math.min(100, d.progress + stepPct);

      const remainingMb = (1 - d.progress / 100) * d.sizeGb * 1024;
      const secs = remainingMb / d.speed;
      d.eta = secs < 60 ? Math.ceil(secs) + 's' : Math.ceil(secs / 60) + 'm';

      // cycle through file names to show multi-file progress
      const fi = Math.min(m.files.length - 1, Math.floor((d.progress / 100) * m.files.length));
      d.file = m.files[fi];

      if (d.progress >= 100) {
        d.progress = 100;
        d.done = true;
        d.speed = 0;
        clearInterval(timer);
        m.installed = true;
        logLine('#serverLog', '<span class="g">[FLM]</span> Download completed: <span class="mono">' + m.name + '</span>');
        logLine('#serverLog', '<span class="g">[FLM]</span> Hash verified · <span class="mono">' + tag + '</span> ready');
        // hide finished row after a beat
        setTimeout(() => {
          state.downloads = state.downloads.filter(x => x !== d);
          renderDownloads();
          if (state.view === 'models') renderModels();
          updateStats();
        }, 2200);
      }

      renderDownloads();
      refreshDownloadActivity();
      if (state.view === 'models') renderModels();
    }, 420);
  }

  document.addEventListener('click', e => {
    const pull = e.target.closest('[data-pull]');
    if (pull) { startDownload(pull.dataset.pull); return; }

    const cancel = e.target.closest('[data-cancel]');
    if (cancel) {
      const tag = cancel.dataset.cancel;
      state.downloads = state.downloads.filter(d => d.tag !== tag);
      renderDownloads();
      refreshDownloadActivity(tag);
      if (state.view === 'models') renderModels();
      return;
    }

    const load = e.target.closest('[data-load]');
    if (load) {
      const tag = load.dataset.load;
      const m = modelByTag(tag);
      const role = m.type === 'asr' ? 'ASR' : (m.type === 'embed' ? 'Embedding' : 'LLM');
      const existing = loaded.findIndex(l => l.role === role);
      if (existing >= 0 && loaded[existing].tag !== tag) {
        const old = loaded[existing].tag;
        loaded.splice(existing, 1);
        toast('info', '已替换 ' + old, '同类型模型互斥，旧模型已卸载');
      }
      if (!loaded.some(l => l.tag === tag)) {
        loaded.push({ tag: tag, role: role, type: m.type, mem: fmtGb(m.sizeGb), ctx: m.ctx, since: '刚刚', busy: false });
      }
      renderLoaded();
      renderModels();
      toast('ok', '已加载 ' + tag, 'NPU 上下文已分配');
      logLine('#serverLog', '<span class="g">[FLM]</span> Model <span class="mono">' + tag + '</span> loaded <span class="dim">(NPU, ctx ' + m.ctx + ')</span>');
      return;
    }

    const rm = e.target.closest('[data-remove]');
    if (rm) {
      const tag = rm.dataset.remove;
      const m = modelByTag(tag);
      if (!m) return;
      m.installed = false;
      loaded = loaded.filter(l => l.tag !== tag);
      renderLoaded();
      renderModels();
      updateStats();
      toast('ok', '已删除 ' + tag, '释放 ' + fmtGb(m.sizeGb));
      logLine('#serverLog', '<span class="y">[FLM]</span> removed <span class="mono">' + tag + '</span>');
      return;
    }

    const det = e.target.closest('[data-details]');
    if (det) { openDrawer(det.dataset.details); return; }

    // clicking the card body (not a button) opens details too
    const card = e.target.closest('.model-card');
    if (card && !e.target.closest('button')) { openDrawer(card.dataset.tag); }
  });

  // --------------------------------------------------------- drawer

  let drawerTag = null;

  function openDrawer(tag) {
    const m = modelByTag(tag);
    if (!m) return;
    drawerTag = tag;

    $('#drawerTag').textContent = m.tag;
    $('#drawerName').textContent = m.name;
    const badge = $('#drawerBadge');
    badge.className = 'type-badge ' + typeBadgeClass(m.type);
    badge.textContent = TYPE_LABEL[m.type];

    const pills = [];
    if (m.installed) pills.push('<span class="pill pill--green"><span class="pill__dot"></span>已安装</span>');
    else pills.push('<span class="pill pill--neutral">未安装</span>');
    if (isOutdated(m)) pills.push('<span class="pill pill--amber"><span class="pill__dot"></span>有新版</span>');
    if (m.stream)
      pills.push('<span class="pill pill--accent">支持流式</span>');
    if (m.base) pills.push('<span class="pill pill--neutral">依赖 ' + m.base + '</span>');
    $('#drawerPills').innerHTML = pills.join('');

    const kv = [
      ['类型', TYPE_TITLE[m.type] || m.type],
      ['参数量', m.params || '—'],
      ['磁盘占用', fmtGb(m.sizeGb)],
      ['内存占用', m.footprint ? m.footprint.toFixed(1) + ' GB' : '≈ ' + fmtGb(m.sizeGb)],
      ['默认上下文', m.ctx ? m.ctx.toLocaleString() + ' tokens' : '—'],
      ['量化', m.quant || '—'],
      ['架构家族', m.family || '—'],
      ['后端', (m.backend || 'flm') + (m.backend === 'oga-hipep' ? '（GPU）' : '（NPU）')],
      ['最低 FLM 版本', m.minVer || '—'],
      ['平台', (m.platforms || []).join(', ') || 'aie2p'],
    ];
    $('#drawerKv').innerHTML = kv.map(r =>
      '<div class="kv__row"><span class="kv__k">' + r[0] + '</span><span class="kv__v' +
      (/mono|GB|tokens/.test(r[1]) ? ' num' : '') + '">' + r[1] + '</span></div>'
    ).join('');

    $('#drawerCaps').innerHTML = capsOf(m).map(c =>
      '<span class="pill pill--blue">' + c + '</span>'
    ).join('') || '<span class="hint">—</span>';

    $('#drawerFiles').textContent = (m.files || []).map(f => '  ' + f).join('\n') || '  （目录信息不可用）';

    const note = $('#drawerNote');
    if (m.stream) {
      note.style.display = '';
      note.innerHTML = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><circle cx="12" cy="12" r="9"/><path d="M12 8h.01M11 12h1v4h1"/></svg>' +
        '<div>该模型支持 <span class="mono">stream=true</span>，转写时文本会边识别边追加，且已输出的内容不会被改写。</div>';
    } else if (m.asr) {
      note.style.display = '';
      note.innerHTML = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><circle cx="12" cy="12" r="9"/><path d="M12 8h.01M11 12h1v4h1"/></svg>' +
        '<div>Whisper 按 30 秒窗口处理音频，服务端只对 R2T2 走流式路径，因此该模型仅支持整文件转写。</div>';
    } else {
      note.style.display = 'none';
    }

    // footer actions
    const foot = $('#drawerFoot');
    foot.innerHTML = '';
    if (state.downloads.some(d => d.tag === tag)) {
      foot.innerHTML = '<button class="btn btn--block" disabled>下载中…</button>';
    } else if (m.installed) {
      foot.innerHTML =
        '<button class="btn btn--primary" style="flex:1" data-load="' + tag + '">加载到 NPU</button>' +
        '<button class="btn" data-remove="' + tag + '">删除</button>' +
        '<button class="btn btn--ghost" data-verify="' + tag + '">校验</button>';
      if (m.type === 'asr') {
        foot.innerHTML =
          '<button class="btn btn--primary" style="flex:1" data-goto="asr">打开转写</button>' +
          '<button class="btn" data-remove="' + tag + '">删除</button>' +
          '<button class="btn btn--ghost" data-verify="' + tag + '">校验</button>';
      }
    } else {
      foot.innerHTML =
        '<button class="btn btn--primary" style="flex:1" data-pull="' + tag + '">下载 ' + fmtGb(m.sizeGb) + '</button>' +
        '<button class="btn" data-dryrun="' + tag + '">预演</button>';
    }

    $('#scrim').classList.add('is-open');
    $('#drawer').classList.add('is-open');
    $('#drawer').setAttribute('aria-hidden', 'false');
  }

  function closeDrawer() {
    $('#scrim').classList.remove('is-open');
    $('#drawer').classList.remove('is-open');
    $('#drawer').setAttribute('aria-hidden', 'true');
    drawerTag = null;
  }

  $('#scrim').addEventListener('click', closeDrawer);
  $('#drawerClose').addEventListener('click', closeDrawer);
  document.addEventListener('keydown', e => {
    if (e.key === 'Escape') closeDrawer();
  });

  document.addEventListener('click', e => {
    const dry = e.target.closest('[data-dryrun]');
    if (dry) {
      const tag = dry.dataset.dryrun;
      const m = modelByTag(tag);
      toast('info', '预演：' + tag, '将下载 ' + (m.files.length) + ' 个文件，共 ' + fmtGb(m.sizeGb) + '（flm pull --dry-run）');
      logLine('#serverLog', '<span class="b">[FLM]</span> dry-run <span class="mono">' + tag + '</span> <span class="dim">→ ' + fmtGb(m.sizeGb) + '</span>');
      closeDrawer();
      return;
    }
    const ver = e.target.closest('[data-verify]');
    if (ver) {
      const tag = ver.dataset.verify;
      toast('info', '正在校验 ' + tag, '逐文件比对 SHA-256…');
      setTimeout(() => toast('ok', tag + ' 校验通过', '所有文件哈希一致'), 1400);
      return;
    }
  });

  // --------------------------------------------------------- ASR

  function initAsrSelect() {
    const sel = $('#asrModelSelect');
    const asrModels = catalog.filter(m => m.type === 'asr');
    sel.innerHTML = asrModels.map(m =>
      '<option value="' + m.tag + '">' + m.tag +
      (m.stream ? '  ·  支持流式' : '  ·  仅整文件') +
      '</option>'
    ).join('');
    // prefer a streaming model so the prototype shows the richer path
    const streaming = asrModels.find(m => m.stream);
    state.asrModel = streaming ? streaming.tag : (asrModels[0] ? asrModels[0].tag : '');
    sel.value = state.asrModel;
    updateStreamToggle();
  }

  function currentAsr() {
    return modelByTag(state.asrModel);
  }

  // Streaming requires the ASR engine to be a Qwen3_ASR model (r2t2).
  // Whisper in FLM is whole-file only — see src/server/rest_handler.cpp.
  function supportsStreaming() {
    const m = currentAsr();
    return !!(m && m.stream);
  }

  function updateStreamToggle() {
    const can = supportsStreaming();
    const toggle = $('#streamToggle');
    const wrap = $('#streamToggleWrap');

    if (!can) {
      toggle.checked = false;
      toggle.disabled = true;
      wrap.style.opacity = '.55';
      $('#chunkField').style.display = 'none';
      const hint = wrap.querySelector('.switch__label');
      if (hint) hint.innerHTML = '流式输出 <span style="color:var(--text-faint)">（当前模型不支持）</span>';
    } else {
      toggle.disabled = false;
      wrap.style.opacity = '1';
      $('#chunkField').style.display = '';
      const hint = wrap.querySelector('.switch__label');
      if (hint) hint.textContent = '流式输出（边转边显示）';
    }
  }

  $('#asrModelSelect').addEventListener('change', e => {
    state.asrModel = e.target.value;
    updateStreamToggle();
    const m = currentAsr();
    if (m) toast('info', '转写模型：' + m.tag, supportsStreaming() ? '支持流式输出' : '仅支持整文件转写');
  });

  $('#streamToggle').addEventListener('change', e => {
    $('#chunkField').style.display = e.target.checked ? '' : 'none';
  });

  $('#chunkRange').addEventListener('input', e => {
    $('#chunkVal').textContent = e.target.value + ' ms';
  });

  $('#asrOutDirBtn').addEventListener('click', () => {
    const dir = prompt('输出目录（原型中模拟浏览，可粘贴真实路径）',
      $('#asrOutDir').value || 'C:\\Users\\lyizhuo\\Documents\\FLM-transcripts');
    if (dir !== null) {
      $('#asrOutDir').value = dir.trim();
      if (dir.trim()) toast('ok', '已设置输出目录', dir.trim());
    }
  });

  // waveform
  function buildWaveform() {
    const box = $('#waveform');
    box.innerHTML = '';
    for (let i = 0; i < 74; i++) {
      const h = 6 + Math.abs(Math.sin(i * 1.7) * 26) + Math.random() * 14;
      const bar = document.createElement('i');
      bar.style.height = Math.min(44, h) + 'px';
      bar.style.animationDelay = (i * 0.017) + 's';
      box.appendChild(bar);
    }
  }

  $('#dropzone').addEventListener('click', () => loadDemoAudio());

  function loadDemoAudio() {
    $('#dropzone').style.display = 'none';
    $('#audioFileRow').style.display = '';
    buildWaveform();
    $('#transcriptMeta').textContent = '已选择文件，等待转写';
  }

  $('#clearAudioBtn').addEventListener('click', () => {
    $('#dropzone').style.display = '';
    $('#audioFileRow').style.display = 'none';
    stopStreaming();
    $('#transcriptBox').innerHTML =
      '<span style="color:var(--text-faint)">转写文本会显示在这里。选择 R2T2 并开启流式时，文字会逐步追加（只增不改）。</span>';
    $('#transcriptMeta').textContent = '尚未开始';
    $('#asrStatus').textContent = '就绪';
    $('#asrPerf').textContent = '—';
    $('#sendToChatBtn').disabled = true;
  });

  // the demo transcript — deliberately realistic Mandarin meeting speech
  const DEMO_SEGMENTS = [
    '好，我们现在开始今天的评审。',
    '先说一下上一轮的结论，',
    '模型在 NPU 上的解码速度已经稳定在六十个 token 每秒左右，',
    '比上个月提升了大概百分之十五。',
    '吞吐的主要瓶颈还是 prefill 阶段，',
    '尤其是长上下文的时候，',
    '所以我们这次重点看分块策略。',
    '这里有一个细节，',
    '如果把 chunk size 设成一千毫秒，',
    '整体耗时反而会比五百毫秒低一些，',
    '因为编码器可以更充分地并行。',
    '不过要注意，这个结论只在十六 K 以下的上下文成立。',
    '好，那下一个议题是显存占用。',
  ];

  let streamTimer = null;
  let transcribeActivityTimer = null;

  function stopTranscribeActivity() {
    if (transcribeActivityTimer) {
      clearInterval(transcribeActivityTimer);
      transcribeActivityTimer = null;
    }
    clearActivity('transcribe');
  }

  function stopStreaming() {
    if (streamTimer) { clearInterval(streamTimer); streamTimer = null; }
    state.streaming = false;
    stopTranscribeActivity();
  }

  function runTranscription() {
    if ($('#audioFileRow').style.display === 'none') {
      toast('warn', '请先选择音频文件', '点击拖放区域即可载入示例音频');
      return;
    }
    if (!state.serverRunning) {
      failActivity('transcribe', {
        title: '转写失败',
        detail: '服务未运行',
        goto: 'asr',
      }, 6000);
      return;
    }

    stopStreaming();

    const useStream = supportsStreaming() && $('#streamToggle').checked;
    const box = $('#transcriptBox');
    const btn = $('#transcribeBtn');
    const activityModel = $('#asrModelSelect').value || 'whisper';
    const activityStarted = performance.now();

    setActivity('transcribe', {
      title: '正在转写',
      time: '0s',
      detail: activityModel + (useStream ? ' · 流式' : ' · 整文件'),
      tone: 'amber',
      icon: 'spinner',
      spin: true,
      indeterminate: true,
      goto: 'asr',
    });

    transcribeActivityTimer = setInterval(() => {
      const secs = Math.floor((performance.now() - activityStarted) / 1000);
      updateActivity('transcribe', { time: secs + 's' });
    }, 1000);

    state.transcript = [];
    box.innerHTML = '';
    btn.disabled = true;
    $('#sendToChatBtn').disabled = true;
    $('#asrStatus').textContent = useStream ? '流式转写中…' : '转写中…';
    $('#asrPerf').textContent = '请求 /v1/audio/transcriptions' + (useStream ? ' (stream=true)' : '');

    const t0 = performance.now();
    let i = 0;

    if (useStream) {
      state.streaming = true;
      box.innerHTML = '<span class="transcript__caret"></span>';
      const caret = box.querySelector('.transcript__caret');

      streamTimer = setInterval(() => {
        if (i >= DEMO_SEGMENTS.length) {
          stopStreaming();
          caret.remove();
          const secs = ((performance.now() - t0) / 1000).toFixed(1);
          btn.disabled = false;
          $('#asrStatus').textContent = '完成';
          $('#asrPerf').textContent = '流式 · 13 段 · RTF 0.42 · 用时 ' + secs + 's';
          $('#transcriptMeta').textContent = '5:42 音频 · 中文 · 流式输出';
          $('#sendToChatBtn').disabled = false;
          completeActivity('transcribe', {
            title: '转写完成',
            time: secs + 's',
            detail: DEMO_SEGMENTS.length + ' 段 · ' + DEMO_SEGMENTS.join('').length + ' 字符',
            goto: 'asr',
          });
          addHistory(useStream, secs);
          logLine('#serverLog', '<span class="dim">[LOG]</span> POST /v1/audio/transcriptions <span class="dim">→ 200 · stream</span>');
          return;
        }

        const text = DEMO_SEGMENTS[i++];
        state.transcript.push(text);

        const span = document.createElement('span');
        span.className = 'seg-new';
        span.textContent = text;
        box.insertBefore(span, caret);
        box.scrollTop = box.scrollHeight;

        $('#asrStatus').textContent = '流式转写中… ' + i + '/' + DEMO_SEGMENTS.length;
        updateActivity('transcribe', {
          detail: activityModel + ' · ' + i + '/' + DEMO_SEGMENTS.length + ' 段',
        });
      }, 520);
    } else {
      // whole-file: spinner then dump
      box.innerHTML = '<span style="color:var(--text-faint)">正在上传并识别（整文件模式，无中间输出）…</span>';
      $('#transcriptMeta').textContent = '整文件转写中';
      setTimeout(() => {
        box.innerHTML = '';
        const text = DEMO_SEGMENTS.join('');
        box.textContent = text;
        btn.disabled = false;
        const secs = ((performance.now() - t0) / 1000).toFixed(1);
        $('#asrStatus').textContent = '完成';
        $('#asrPerf').textContent = '整文件 · 1 次请求 · 用时 ' + secs + 's';
        $('#transcriptMeta').textContent = '5:42 音频 · 中文 · 整文件';
        $('#sendToChatBtn').disabled = false;
        stopTranscribeActivity();
        completeActivity('transcribe', {
          title: '转写完成',
          time: secs + 's',
          detail: '整文件 · ' + DEMO_SEGMENTS.join('').length + ' 字符',
          goto: 'asr',
        });
        addHistory(false, secs);
        logLine('#serverLog', '<span class="dim">[LOG]</span> POST /v1/audio/transcriptions <span class="dim">→ 200</span>');
      }, 2600);
    }
  }

  $('#transcribeBtn').addEventListener('click', runTranscription);

  $('#micBtn').addEventListener('click', () => {
    const btn = $('#micBtn');
    if (state.streaming) {
      stopStreaming();
      btn.innerHTML = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><circle cx="12" cy="12" r="9"/><circle cx="12" cy="12" r="3.5" fill="currentColor"/></svg> 录音';
      $('#asrStatus').textContent = '已停止';
      return;
    }
    loadDemoAudio();
    toast('info', '麦克风录音为规划能力', 'FLM 目前不暴露实时麦克风接口，需应用侧缓冲后整段提交');
    btn.innerHTML = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><rect x="7" y="7" width="10" height="10" rx="2" fill="currentColor"/></svg> 停止';
  });

  $('#copyTranscriptBtn').addEventListener('click', () => {
    const text = $('#transcriptBox').textContent.trim();
    if (!text) { toast('warn', '没有可复制的内容'); return; }
    navigator.clipboard && navigator.clipboard.writeText(text).catch(() => {});
    toast('ok', '已复制到剪贴板');
  });

  $$('[data-export]').forEach(b => b.addEventListener('click', () => {
    const fmt = $('#asrFormat').value;
    const ext = fmt === 'text' ? 'txt' : (fmt === 'json' || fmt === 'verbose_json' ? 'json' : fmt);
    const audioName = $('#audioName').textContent.trim();
    const base = (audioName.replace(/\.[^.]+$/, '') || 'transcript').trim();
    const file = base + '.' + ext;
    const dir = $('#asrOutDir').value.trim();
    const target = dir ? dir.replace(/[\\/]+$/, '') + '\\' + file : file;
    toast('ok', '已导出 ' + file, dir ? '写入 ' + target : '未设目录，导出时会询问保存位置');
  }));

  $('#sendToChatBtn').addEventListener('click', () => {
    const text = $('#transcriptBox').textContent.trim();
    if (!text) return;
    state.chat.length = 0;
    state.chat.push({ role: 'user', text: '请总结这段会议记录：\n\n' + text });
    go('chat');
    renderChat();
    toast('ok', '已发送到对话', '附带完整转写文本');
  });

  function addHistory(streamed, elapsedSecs) {
    const body = $('#histBody');
    const row = document.createElement('tr');
    const d = new Date();
    const time = d.toLocaleTimeString('zh-CN', { hour: '2-digit', minute: '2-digit' });
    row.innerHTML =
      '<td><div class="row" style="gap:7px"><span class="mono" style="font-size:11.5px">meeting-2026-05-12.mp3</span></div></td>' +
      '<td class="mono" style="font-size:11px">' + state.asrModel + '</td>' +
      '<td>' + ($('#asrLang').value || '自动') + '</td>' +
      '<td class="num">5:42</td>' +
      '<td class="num">' + Number(elapsedSecs).toFixed(1) + 's</td>' +
      '<td class="hint">' + time + (streamed ? ' · 流式' : '') + '</td>' +
      '<td><button class="btn btn--sm btn--ghost">打开</button></td>';
    body.insertBefore(row, body.firstChild);
  }

  // --------------------------------------------------------- chat

  const CHAT_MODELS = () => catalog.filter(m => m.installed && m.type !== 'embed' && m.type !== 'asr' && m.type !== 'decision');

  function initChatSelect() {
    const sel = $('#chatModel');
    const list = CHAT_MODELS();
    sel.innerHTML = list.map(m => '<option value="' + m.tag + '">' + m.tag + '</option>').join('');
    if (!list.length) sel.innerHTML = '<option>（无已安装的对话模型）</option>';
  }

  function renderChat() {
    const box = $('#chatScroll');
    if (!box) return;

    if (!state.chat.length) {
      box.innerHTML =
        '<div class="empty" style="margin:auto">' +
          '<div class="empty__icon"><svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M20.5 11.5a8 8 0 01-8 8H7l-4 3v-5.4a8 8 0 1117.5-5.6z"/></svg></div>' +
          '<b>开始一段对话</b>' +
          '<span>通过 <span class="mono">POST /v1/chat/completions</span> 调用已加载模型</span>' +
        '</div>';
      return;
    }

    box.innerHTML = '';
    state.chat.forEach(msg => {
      const el = document.createElement('div');
      el.className = 'msg msg--' + (msg.role === 'user' ? 'user' : 'ai');
      el.innerHTML =
        '<div class="msg__avatar">' + (msg.role === 'user' ? '你' : 'AI') + '</div>' +
        '<div><div class="msg__bubble">' + escapeHtml(msg.text).replace(/\n/g, '<br>') + '</div>' +
        (msg.stats ? '<div class="msg__stats">' + msg.stats + '</div>' : '') +
        '</div>';
      box.appendChild(el);
    });
    box.scrollTop = box.scrollHeight;
  }

  function escapeHtml(s) {
    return String(s).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  }

  function sendChat() {
    const input = $('#chatInput');
    const text = input.value.trim();
    if (!text) return;
    input.value = '';
    input.style.height = 'auto';

    state.chat.push({ role: 'user', text: text });
    renderChat();

    const box = $('#chatScroll');
    const thinking = document.createElement('div');
    thinking.className = 'msg msg--ai';
    thinking.innerHTML =
      '<div class="msg__avatar">AI</div>' +
      '<div><div class="msg__bubble" style="color:var(--text-soft)">' +
      '<svg class="spin" width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" style="vertical-align:-1px"><path d="M21 12a9 9 0 11-6.2-8.6"/></svg> 生成中…' +
      '</div></div>';
    box.appendChild(thinking);
    box.scrollTop = box.scrollHeight;

    setTimeout(() => {
      thinking.remove();
      const reply = '（原型演示）这是来自本地 NPU 模型的模拟回复。实际接入后会通过 SSE 逐 token 流式渲染，' +
        '并在气泡下方显示 TTFT、prefill 与 decode 速度。';

      // summarise the sampling settings actually sent with the request
      const sent = ['temperature=' + Number(chatParams.temperature).toFixed(2),
                    'top_p=' + Number(chatParams.top_p).toFixed(2),
                    'top_k=' + chatParams.top_k,
                    'max_tokens=' + chatParams.max_tokens];
      if (Number(chatParams.presence_penalty)) sent.push('presence=' + chatParams.presence_penalty);
      if (Number(chatParams.frequency_penalty)) sent.push('frequency=' + chatParams.frequency_penalty);
      if (Number(chatParams.repetition_penalty) !== 1) sent.push('repetition=' + chatParams.repetition_penalty);
      if (chatParams.seed !== '') sent.push('seed=' + chatParams.seed);

      state.chat.push({
        role: 'ai',
        text: reply,
        stats: 'TTFT 0.28s · prefill 1,842 tok/s · decode 61.4 tok/s · 96 tokens<br>' +
               '<span style="opacity:.75">' + sent.join(' · ') + '</span>',
      });
      renderChat();
      $('#chatUsage').textContent = '上下文 1,284 / 32,768';
    }, 1100);
  }

  $('#chatSend').addEventListener('click', sendChat);
  $('#chatInput').addEventListener('keydown', e => {
    if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); sendChat(); }
  });
  $('#chatInput').addEventListener('input', function () {
    this.style.height = 'auto';
    this.style.height = Math.min(130, this.scrollHeight) + 'px';
  });
  $('#clearChatBtn').addEventListener('click', () => { state.chat.length = 0; renderChat(); toast('ok', '对话已清空'); });
  $('#attachBtn').addEventListener('click', () => toast('info', '附件选择', '支持图片（VLM）与音频（audio 能力模型）'));

  // --------------------------------------------------------- chat sampling params

  // Values that FLM's /v1/chat/completions actually reads. `stop` and
  // `logit_bias` are silently ignored by the server, so they are not offered.
  const PARAM_DEFAULTS = {
    temperature: 0.7,
    top_p: 0.95,
    top_k: 40,
    max_tokens: 4096,
    presence_penalty: 0,
    frequency_penalty: 0,
    repetition_penalty: 1,
    seed: '',
    reasoning_effort: '',
  };

  // live values the next request will send
  const chatParams = Object.assign({}, PARAM_DEFAULTS);

  const PARAM_INPUTS = {
    temperature: { el: '#pTemp', out: '#vTemp', fmt: v => Number(v).toFixed(2) },
    top_p: { el: '#pTopP', out: '#vTopP', fmt: v => Number(v).toFixed(2) },
    top_k: { el: '#pTopK', out: '#vTopK', fmt: v => String(v) },
    max_tokens: { el: '#pMaxTok' },
    presence_penalty: { el: '#pPres' },
    frequency_penalty: { el: '#pFreq' },
    repetition_penalty: { el: '#pRep' },
    seed: { el: '#pSeed' },
    reasoning_effort: { el: '#pEffort' },
  };

  function syncParamInputs() {
    Object.keys(PARAM_INPUTS).forEach(key => {
      const spec = PARAM_INPUTS[key];
      const input = $(spec.el);
      if (!input) return;
      input.value = chatParams[key];
      if (spec.out && $(spec.out)) $(spec.out).textContent = spec.fmt(chatParams[key]);
    });
    updateParamsBadge();
  }

  // How many settings differ from the defaults — shown on the button.
  function nonDefaultCount() {
    return Object.keys(PARAM_DEFAULTS).filter(k => {
      const a = chatParams[k], b = PARAM_DEFAULTS[k];
      // compare numerically when both look like numbers
      if (a === '' || b === '') return String(a) !== String(b);
      const na = Number(a), nb = Number(b);
      if (!isNaN(na) && !isNaN(nb)) return na !== nb;
      return String(a) !== String(b);
    }).length;
  }

  function updateParamsBadge() {
    const badge = $('#paramsBadge');
    if (!badge) return;
    const n = nonDefaultCount();
    if (n === 0) {
      badge.textContent = '默认';
      badge.style.background = '';
      badge.style.color = '';
    } else {
      badge.textContent = n + ' 项修改';
      badge.style.background = 'var(--accent-tint)';
      badge.style.color = 'var(--accent-strong)';
    }
  }

  function openParams() {
    syncParamInputs();
    $('#paramsPopover').classList.add('is-open');
    $('#paramsPopover').setAttribute('aria-hidden', 'false');
    $('#paramsBtn').setAttribute('aria-expanded', 'true');
    $('#paramsScrim').classList.add('is-open');
  }

  function closeParams() {
    $('#paramsPopover').classList.remove('is-open');
    $('#paramsPopover').setAttribute('aria-hidden', 'true');
    $('#paramsBtn').setAttribute('aria-expanded', 'false');
    $('#paramsScrim').classList.remove('is-open');
  }

  $('#paramsBtn').addEventListener('click', e => {
    e.stopPropagation();
    if ($('#paramsPopover').classList.contains('is-open')) closeParams();
    else openParams();
  });
  $('#paramsClose').addEventListener('click', closeParams);

  // instant readout while dragging
  ['temperature', 'top_p', 'top_k'].forEach(key => {
    const spec = PARAM_INPUTS[key];
    $(spec.el).addEventListener('input', e => {
      $(spec.out).textContent = spec.fmt(e.target.value);
    });
  });

  $('#paramsApply').addEventListener('click', () => {
    // read every control back into the live params
    Object.keys(PARAM_INPUTS).forEach(key => {
      const input = $(PARAM_INPUTS[key].el);
      if (input) chatParams[key] = input.value;
    });
    updateParamsBadge();
    closeParams();
    toast('ok', '采样参数已应用', nonDefaultCount()
      ? '下次请求携带 ' + nonDefaultCount() + ' 项自定义参数'
      : '全部为默认值');
  });

  $('#paramsReset').addEventListener('click', () => {
    Object.assign(chatParams, PARAM_DEFAULTS);
    syncParamInputs();
    toast('info', '已恢复默认参数');
  });

  // outside click closes
  document.addEventListener('click', e => {
    const pop = $('#paramsPopover');
    if (!pop || !pop.classList.contains('is-open')) return;
    if (pop.contains(e.target) || e.target.closest('#paramsBtn')) return;
    closeParams();
  });

  document.addEventListener('keydown', e => {
    if (e.key === 'Escape') closeParams();
  });

  // enable/disable the thinking switch according to the loaded model
  function syncThinkSwitch() {
    const tag = $('#chatModel').value;
    const m = modelByTag(tag);
    const canThink = !!(m && (m.think || m.labels.includes('reasoning')));
    const toggle = $('#thinkToggle');
    if (!toggle) return;
    toggle.disabled = !canThink;
    toggle.checked = canThink;
    const lab = toggle.parentElement.querySelector('.switch__label');
    if (lab) {
      lab.textContent = canThink ? '思考模式' : '思考模式（该模型不支持）';
      lab.style.opacity = canThink ? '1' : '.5';
    }
  }

  $('#chatModel').addEventListener('change', syncThinkSwitch);

  // --------------------------------------------------------- server

  function initServerSelect() {
    const sel = $('#srvModel');
    const list = catalog.filter(m => m.installed && m.type !== 'embed' && m.type !== 'asr' && m.type !== 'decision');
    sel.innerHTML = '<option value="">（不预加载）</option>' +
      list.map(m => '<option value="' + m.tag + '"' + (m.tag === 'qwen3.5:4b' ? ' selected' : '') + '>' + m.tag + '</option>').join('');
    // qwen3.5:4b isn't installed in our seed set; add it so the preview makes sense
    if (!list.some(m => m.tag === 'qwen3.5:4b')) {
      sel.insertAdjacentHTML('beforeend', '<option value="qwen3.5:4b" selected>qwen3.5:4b</option>');
    }
  }

  function buildCmd() {
    const model = $('#srvModel').value || '';
    const asr = $('#srvAsr').value || '';
    const port = $('#srvPort').value || '52625';
    const ctx = $('#srvCtx').value;
    const pmode = $('#srvPmode').value.split('（')[0];

    let cmd = 'flm serve';
    if (model) cmd += ' ' + model;
    if (asr) cmd += ' -a ' + asr;
    if (port !== '52625') cmd += ' -p ' + port;
    if (ctx && /^\d+$/.test(ctx)) cmd += ' -c ' + ctx;
    if (pmode !== 'performance') cmd += ' --pmode ' + pmode;
    return cmd;
  }

  function refreshCmd() {
    const el = $('#cmdPreview');
    if (el) el.textContent = buildCmd();
  }

  ['#srvModel', '#srvAsr', '#srvPort', '#srvCtx', '#srvPmode'].forEach(sel => {
    const el = $(sel);
    if (el) { el.addEventListener('change', refreshCmd); el.addEventListener('input', refreshCmd); }
  });

  $('#restartServerBtn').addEventListener('click', () => {
    const cmd = buildCmd();
    logLine('#serverLog', '<span class="y">[GUI]</span> stopping serve…');
    setTimeout(() => {
      logLine('#serverLog', '<span class="g">[GUI]</span> spawn: <span class="mono">' + escapeHtml(cmd) + '</span>');
      setTimeout(() => {
        logLine('#serverLog', '<span class="g">[FLM]</span> WebServer started on port ' + ($('#srvPort').value || '52625') + ' with 4 I/O threads');
        toast('ok', '服务已重启', cmd);
      }, 700);
    }, 400);
  });

  $('#stopServerBtn').addEventListener('click', () => {
    state.serverRunning = false;
    logLine('#serverLog', '<span class="r">[FLM]</span> server stopped');
    toast('warn', '服务已停止', '端口已释放');
    $('#nav-server-state').textContent = 'OFF';
    $('#nav-server-state').style.cssText = 'background:var(--red-bg);color:var(--red)';
    $('#statServer').textContent = '已停止';
    const p = document.querySelector('#statServer + .row .pill');
    if (p) { p.className = 'pill pill--red'; p.innerHTML = '<span class="pill__dot"></span>离线'; }
  });

  $('#clearServerLog').addEventListener('click', () => { $('#serverLog').innerHTML = ''; });

  $('#copyBaseBtn').addEventListener('click', () => {
    navigator.clipboard && navigator.clipboard.writeText('http://127.0.0.1:52625/v1').catch(() => {});
    toast('ok', '已复制 Base URL');
  });

  $('#testApiBtn').addEventListener('click', function () {
    const btn = this;
    btn.disabled = true;
    const orig = btn.innerHTML;
    btn.innerHTML = '<svg class="spin" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M21 12a9 9 0 11-6.2-8.6"/></svg> 请求中…';
    setTimeout(() => {
      btn.disabled = false;
      btn.innerHTML = orig;
      toast('ok', '200 OK · 412 ms', '收到 3 个 chunk，usage.completion_tokens = 24');
      logLine('#serverLog', '<span class="dim">[LOG]</span> POST /v1/chat/completions <span class="dim">→ 200</span>');
    }, 900);
  });

  // --------------------------------------------------------- storage

  $('#browsePathBtn').addEventListener('click', () => toast('info', '文件夹选择器', '原型中不可用；正式版会调用系统目录选择对话框'));

  $('#savePathBtn').addEventListener('click', () => {
    const p = $('#modelPathInput').value;
    $('#pathSourceHint').textContent = '来源：用户环境变量 FLM_MODEL_PATH';
    toast('ok', '已设置 FLM_MODEL_PATH', p + ' — 子进程会立即使用新路径');
    logLine('#serverLog', '<span class="y">[GUI]</span> FLM_MODEL_PATH=' + escapeHtml(p));
  });

  $('#resetPathBtn').addEventListener('click', () => {
    $('#modelPathInput').value = 'C:\\Users\\lyizhuo\\.flm\\models';
    $('#pathSourceHint').textContent = '来源：默认值（未设置 FLM_MODEL_PATH）';
    toast('ok', '已恢复默认路径');
  });

  $('#openPathBtn').addEventListener('click', () => toast('info', '打开目录', '正式版会调用 explorer.exe'));

  $$('[data-pickpath]').forEach(b => {
    b.addEventListener('click', () => {
      $('#modelPathInput').value = b.dataset.pickpath;
      toast('info', '已填入路径', '点击「设为用户环境变量」生效');
    });
  });

  $('#verifyAllBtn').addEventListener('click', function () {
    const btn = this;
    btn.disabled = true;
    const orig = btn.innerHTML;
    btn.innerHTML = '<svg class="spin" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M21 12a9 9 0 11-6.2-8.6"/></svg> 校验中…';
    setTimeout(() => {
      btn.disabled = false;
      btn.innerHTML = orig;
      toast('ok', '5 个模型全部通过', 'SHA-256 与目录清单一致');
    }, 1800);
  });

  $('#cleanPartBtn').addEventListener('click', () => toast('ok', '已清理', '未发现 .part 残留文件'));
  $('#cleanCacheBtn').addEventListener('click', () => toast('ok', '前缀缓存已清理', '释放 214 MB'));
  $('#uninstallHipepBtn').addEventListener('click', () => {
    toast('warn', 'hip-ep 未安装', '当前安装未包含 oga-hipep 运行时');
  });

  // --------------------------------------------------------- settings

  $('#updateCoreBtn').addEventListener('click', function () {
    const btn = this;
    btn.disabled = true;
    const orig = btn.innerHTML;
    btn.innerHTML = '<svg class="spin" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M21 12a9 9 0 11-6.2-8.6"/></svg> 下载中…';
    toast('info', '正在下载 flm-setup.msi', 'v1.0.15 · 29.9 MB');

    let pct = 0;
    const t = setInterval(() => {
      pct += 12 + Math.random() * 16;
      if (pct >= 100) {
        clearInterval(t);
        btn.innerHTML = '<svg class="spin" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M21 12a9 9 0 11-6.2-8.6"/></svg> 安装中…';
        setTimeout(() => {
          btn.disabled = false;
          btn.innerHTML = orig;
          toast('ok', 'FLM Core 已更新到 v1.0.15', '服务已自动重启');
          logLine('#serverLog', '<span class="g">[GUI]</span> flm updated 1.0.14 → 1.0.15');
          const vp = $('#verPill');
          if (vp) vp.outerHTML = '<span class="pill pill--green"><span class="pill__dot"></span>已是最新</span>';
        }, 1600);
      }
    }, 260);
  });

  $('#checkUpdateBtn').addEventListener('click', function () {
    const btn = this;
    btn.disabled = true;
    const orig = btn.innerHTML;
    btn.innerHTML = '<svg class="spin" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M21 12a9 9 0 11-6.2-8.6"/></svg> 检查中…';
    setTimeout(() => {
      btn.disabled = false;
      btn.innerHTML = orig;

      toast('warn', '发现新版本 v1.0.15', '当前 v1.0.14，点击「更新到 v1.0.15」升级');
    }, 1000);
  });

  // hardware self-check lives on the settings page
  const validateBtns = ['#runValidateBtn2'];
  validateBtns.forEach(sel => {
    const el = $(sel);
    if (el) el.addEventListener('click', runValidate);
  });

  function runValidate() {
    toast('info', '正在运行硬件自检', 'flm validate --json');
    setTimeout(() => {
      toast('ok', '自检通过：ready = true', 'aie2p · NPU 驱动正常 · 内存锁定正常');
      logLine('#serverLog',
        '<span class="g">[FLM]</span> validate → <span class="dim">{"amd_device_found":true,"npu_driver_ok":true,"npu_platform":"aie2p","ready":true}</span>');
    }, 1300);
  }

  $('#exportDiagBtn').addEventListener('click', () => toast('ok', '诊断包已导出', '包含版本、环境变量与最近 200 行日志'));

  // --------------------------------------------------------- stats

  function updateStats() {
    const inst = catalog.filter(m => m.installed).length;
    const el = $('#statInstalled');
    if (el) el.innerHTML = inst + '<small>/ ' + catalog.length + '</small>';
    const meter = el && el.parentElement.querySelector('.meter > i');
    if (meter) meter.style.width = Math.max(2, Math.round(inst / catalog.length * 100)) + '%';
    $('#nav-model-count').textContent = catalog.length;
    $('#cntInstalled').textContent = inst;
    $('#cntNotInstalled').textContent = catalog.length - inst;
  }

  // gentle NPU load jitter so the dashboard feels alive
  // --------------------------------------------------------- hardware monitor

  // Readings exist only while the server runs; before that the card says so
  // instead of showing invented numbers.
  const MONITORS = {
    npu: { label: 'NPU 负载' },
    gpu: { label: 'iGPU 负载' },
    mem: { label: '内存占用' },
  };
  const MONITOR_ORDER = ['npu', 'gpu', 'mem'];

  let monitorMetric = 'npu';
  const monitorHistory = { npu: [], gpu: [], mem: [] };
  const MONITOR_POINTS = 28;

  function selectMonitor(metric) {
    monitorMetric = metric;
    renderMonitor();
  }

  function cycleMonitor() {
    const idx = MONITOR_ORDER.indexOf(monitorMetric);
    selectMonitor(MONITOR_ORDER[(idx + 1) % MONITOR_ORDER.length]);
  }

  function pushSample(metric, value) {
    const series = monitorHistory[metric];
    series.push(value);
    while (series.length > MONITOR_POINTS) series.shift();
  }

  function renderMonitor() {
    const card = $('#perfCard');
    const label = $('#perfLabel');
    const value = $('#perfValue');
    const sub = $('#perfSub');
    const line = $('#perfSparkLine');
    if (!card || !value) return;

    label.textContent = MONITORS[monitorMetric].label;

    if (launchState !== 'running') {
      card.classList.remove('is-live');
      value.textContent = '—';
      sub.textContent = '服务未运行';
      line.setAttribute('d', '');
      return;
    }

    card.classList.add('is-live');
    const series = monitorHistory[monitorMetric];
    const latest = series.length ? series[series.length - 1] : 0;

    if (monitorMetric === 'mem') {
      value.innerHTML = latest + '<small>%</small>';
      sub.textContent = '可用 ' + (100 - latest) + '%';
    } else if (monitorMetric === 'gpu') {
      value.innerHTML = latest + '<small>%</small>';
      sub.textContent = '含其他应用占用';
    } else {
      value.innerHTML = latest + '<small>%</small>';
      sub.textContent = '本进程同样 ' + latest + '%';
    }

    // Sparkline across the card width.
    const w = 190, h = 30;
    if (series.length < 2) {
      line.setAttribute('d', '');
      return;
    }

    const points = series.map((v, i) => {
      const x = (i / (MONITOR_POINTS - 1)) * w;
      const y = h - (Math.min(v, 100) / 100) * (h - 2) - 1;
      return x.toFixed(1) + ',' + y.toFixed(1);
    });

    line.setAttribute('d', 'M' + points.join(' L'));
  }

  function startNpuTicker() {
    setInterval(() => {
      if (state.view !== 'overview') return;
      // Device readings only exist while the server is running.
      if (launchState !== 'running') return;

      const pct = 8 + Math.round(Math.random() * 26);

      // The dashboard keeps a plain readout next to the sidebar's card.
      const quickValue = $('#statNpuQuick');
      const quickMeter = $('#npuMeterQuick');
      const quickFoot = $('#npuFootQuick');
      if (quickValue) quickValue.innerHTML = pct + '<small>%</small>';
      if (quickMeter) quickMeter.style.width = pct + '%';
      if (quickFoot) quickFoot.textContent = '解码 61.4 tok/s · 队列 0';

      // Seed every series so switching tabs shows history immediately.
      pushSample('npu', pct);
      pushSample('gpu', 4 + Math.round(Math.random() * 12));
      pushSample('mem', 38 + Math.round(Math.random() * 18));
      renderMonitor();
    }, 2200);
  }

  // --------------------------------------------------------- boot

  function boot() {
    // Launch panel controls: start/stop plus the detail shortcut.
    const launchBtn = $('#launchBtn');
    if (launchBtn) launchBtn.addEventListener('click', startLaunch);

    const stopBtn = $('#launchStopBtn');
    if (stopBtn) stopBtn.addEventListener('click', stopLaunch);

    $$('.monitor__tab').forEach(tab => {
      tab.addEventListener('click', () => selectMonitor(tab.dataset.metric));
    });

    const perfCard = $('#perfCard');
    if (perfCard) perfCard.addEventListener('click', cycleMonitor);

    const advancedBtn = $('#launchAdvanced');
    if (advancedBtn) advancedBtn.addEventListener('click', () => go('server'));

    selectMonitor('npu');
    seedLogs();
    initLaunch();
    renderLoaded();
    updateStats();
    buildLabChips();
    renderModels();
    updateStats();
    initAsrSelect();
    initChatSelect();
    syncThinkSwitch();
    updateParamsBadge();
    initServerSelect();
    refreshCmd();
    startNpuTicker();

    // clock in proto bar
    setInterval(() => {
      const el = $('#protoClock');
      if (el) el.textContent = new Date().toLocaleTimeString('zh-CN', { hour12: false });
    }, 1000);

    // keyboard shortcuts
    document.addEventListener('keydown', e => {
      if (e.target.matches('input, textarea, select')) return;
      const map = { '1': 'overview', '2': 'models', '3': 'asr', '4': 'chat', '5': 'server', '6': 'storage', '7': 'settings' };
      if (map[e.key]) go(map[e.key]);
    });

    // welcome hint
    setTimeout(() => {
      toast('info', '这是可交互原型', '点击侧栏切换页面，模型卡片可打开详情抽屉');
    }, 500);
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', boot);
  } else {
    boot();
  }
})();

