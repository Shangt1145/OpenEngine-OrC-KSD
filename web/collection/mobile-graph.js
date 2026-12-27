(function () {
  const $ = id => document.getElementById(id);
  let opts = null;
  let host = null;
  let graph = null;
  let catalog = [];
  let catalogByOp = new Map();
  let catalogLoaded = false;
  let selectedNodeId = null;
  let compileTimer = 0;

  function toast(text) {
    if (opts && typeof opts.toast === 'function') opts.toast(text);
  }

  function esc(s) {
    return String(s == null ? '' : s);
  }

  function clone(o) {
    return JSON.parse(JSON.stringify(o));
  }

  function normalizeGraph(g) {
    const out = g && typeof g === 'object' ? g : {};
    out.on = out.on || 'deploy';
    out.nodes = Array.isArray(out.nodes) ? out.nodes : [];
    out.edges = Array.isArray(out.edges) ? out.edges : [];
    out.groups = Array.isArray(out.groups) ? out.groups : [];
    for (const n of out.nodes) {
      n.id = String(n.id || '');
      n.kind = String(n.kind || 'action');
      n.op = String(n.op || '');
      n.title = String(n.title || '');
      n.args = n.args && typeof n.args === 'object' ? n.args : {};
      n.x = Number(n.x) || 0;
      n.y = Number(n.y) || 0;
    }
    return out;
  }

  function loadCatalog() {
    if (catalogLoaded) return;
    catalogLoaded = true;
    if (!host || typeof host.getActionCatalog !== 'function') { catalog = []; return; }
    try {
      const res = JSON.parse(String(host.getActionCatalog()));
      if (res && res.ok && Array.isArray(res.actions)) {
        catalog = res.actions;
        catalogByOp = new Map(catalog.map(a => [a.op, a]));
      }
    } catch (_) { catalog = []; }
  }

  function actionTitle(op) {
    const info = catalogByOp.get(op);
    return info && info.title ? info.title : (op || '未选择动作');
  }

  function nextNodeId(prefix) {
    let i = 1;
    const used = new Set(graph.nodes.map(n => n.id));
    while (used.has(prefix + i)) i++;
    return prefix + i;
  }

  function isNarrow() {
    const w = window.visualViewport ? Math.min(window.innerWidth, window.visualViewport.width) : window.innerWidth;
    return w < 600;
  }

  function nextFreePosition(kind) {
    const isValue = kind === 'bind' || kind === 'const';
    const narrow = isNarrow();
    const baseX = isValue ? (narrow ? 6 : 40) : (narrow ? 150 : 340);
    const same = graph.nodes.filter(n => (n.kind === 'bind' || n.kind === 'const') === isValue);
    const y = 24 + same.length * 128;
    return { x: baseX, y };
  }

  function autoLayout() {
    const narrow = isNarrow();
    const actionX = narrow ? 150 : 360;
    const valueX = narrow ? 6 : 40;
    const actions = graph.nodes.filter(n => n.kind !== 'bind' && n.kind !== 'const');
    const values = graph.nodes.filter(n => n.kind === 'bind' || n.kind === 'const');
    const actionY = new Map();
    actions.forEach((n, i) => {
      n.x = actionX;
      n.y = 24 + i * 140;
      actionY.set(n.id, n.y);
    });
    let looseY = 24;
    for (const n of values) {
      const edge = graph.edges.find(e => e.fromNodeId === n.id);
      if (edge && actionY.has(edge.toNodeId)) {
        n.x = valueX;
        n.y = actionY.get(edge.toNodeId) + 10;
      } else {
        n.x = valueX;
        n.y = looseY;
        looseY += 110;
      }
    }
    const maxY = Math.max(600, ...graph.nodes.map(n => n.y + 200));
    const maxX = Math.max(narrow ? 340 : 1000, ...graph.nodes.map(n => n.x + 220));
    $('graphStage').style.width = maxX + 'px';
    $('graphStage').style.height = maxY + 'px';
  }

  function ensureStageSize() {
    const maxY = Math.max(700, ...graph.nodes.map(n => n.y + 220));
    const maxX = Math.max(1000, ...graph.nodes.map(n => n.x + 320));
    const stage = $('graphStage');
    if (parseFloat(stage.style.width) < maxX) stage.style.width = maxX + 'px';
    if (parseFloat(stage.style.height) < maxY) stage.style.height = maxY + 'px';
  }

  function linkedSource(nodeId, port) {
    const edge = graph.edges.find(e => e.toNodeId === nodeId && e.toPort === port);
    if (!edge) return null;
    return graph.nodes.find(n => n.id === edge.fromNodeId) || null;
  }

  function conditionText(node) {
    if (node.rawCondition) return '条件：' + JSON.stringify(node.rawCondition);
    if (node.condition && (node.condition.lhs || node.condition.rhs)) {
      return '条件：' + node.condition.lhs + ' ' + (node.condition.op || '==') + ' ' + node.condition.rhs;
    }
    return '';
  }

  function renderGraph() {
    const wrap = $('graphNodes');
    wrap.replaceChildren();
    ensureStageSize();
    for (const node of graph.nodes) {
      const el = document.createElement('div');
      el.className = 'graph-node kind-' + node.kind + (node.id === selectedNodeId ? ' selected' : '');
      el.dataset.id = node.id;
      el.style.left = node.x + 'px';
      el.style.top = node.y + 'px';

      const head = document.createElement('div');
      head.className = 'graph-node-head';
      const badge = document.createElement('span');
      badge.className = 'graph-node-badge';
      badge.textContent = node.kind === 'action' ? '动作' : node.kind === 'bind' ? '取值' : node.kind === 'const' ? '常量' : node.kind === 'control' ? '控制' : node.kind.toUpperCase();
      const title = document.createElement('span');
      title.className = 'graph-node-title';
      if (node.kind === 'action') title.textContent = actionTitle(node.op);
      else if (node.kind === 'bind') title.textContent = '取值 ' + (node.title || '');
      else if (node.kind === 'const') title.textContent = '常量';
      else title.textContent = node.op || node.title || node.kind;
      head.append(badge, title);
      el.append(head);

      const opLine = document.createElement('div');
      opLine.className = 'graph-node-op';
      if (node.kind === 'action') opLine.textContent = node.op || '（未选择动作）';
      else if (node.kind === 'bind') opLine.textContent = node.op || '（空表达式）';
      else if (node.kind === 'const') opLine.textContent = node.op || '（空）';
      else opLine.textContent = node.op || '';
      el.append(opLine);

      if (node.kind === 'action') {
        const pinsWrap = document.createElement('div');
        pinsWrap.className = 'graph-node-pins';
        const info = catalogByOp.get(node.op);
        const pins = info && info.pins ? info.pins : Object.keys(node.args || {}).map(name => ({ name, label: name }));
        for (const pin of pins) {
          const src = linkedSource(node.id, pin.name);
          const val = src ? ('← ' + (src.kind === 'bind' ? (src.title || '取值') : (src.op || '常量'))) : (node.args && node.args[pin.name] != null ? node.args[pin.name] : '');
          if (!src && !val) continue;
          const row = document.createElement('div');
          row.className = 'graph-pin' + (src ? ' linked' : '');
          const key = document.createElement('b');
          key.textContent = (pin.label || pin.name) + ':';
          const text = document.createElement('span');
          text.textContent = val;
          row.append(key, text);
          pinsWrap.append(row);
        }
        if (pinsWrap.childElementCount) el.append(pinsWrap);
        const cond = conditionText(node);
        if (cond) {
          const condEl = document.createElement('div');
          condEl.className = 'graph-node-cond';
          condEl.textContent = cond;
          el.append(condEl);
        }
      }

      const tap = document.createElement('button');
      tap.type = 'button';
      tap.className = 'graph-node-tap';
      tap.textContent = '编辑节点';
      tap.onclick = ev => { ev.stopPropagation(); openNodeSheet(node); };
      el.append(tap);

      attachDrag(el, head, node);
      wrap.append(el);
    }
    requestAnimationFrame(drawEdges);
  }

  function attachDrag(el, handle, node) {
    let startX = 0, startY = 0, origX = 0, origY = 0, moved = false, pointerId = null;
    handle.addEventListener('pointerdown', ev => {
      pointerId = ev.pointerId;
      startX = ev.clientX; startY = ev.clientY;
      origX = node.x; origY = node.y;
      moved = false;
      try { handle.setPointerCapture(pointerId); } catch (_) { }
      ev.preventDefault();
    });
    handle.addEventListener('pointermove', ev => {
      if (pointerId === null || ev.pointerId !== pointerId) return;
      const dx = ev.clientX - startX;
      const dy = ev.clientY - startY;
      if (!moved && Math.abs(dx) + Math.abs(dy) < 6) return;
      moved = true;
      node.x = Math.max(0, Math.round(origX + dx));
      node.y = Math.max(0, Math.round(origY + dy));
      el.style.left = node.x + 'px';
      el.style.top = node.y + 'px';
      ensureStageSize();
      drawEdges();
    });
    const end = ev => {
      if (pointerId === null || ev.pointerId !== pointerId) return;
      try { handle.releasePointerCapture(pointerId); } catch (_) { }
      pointerId = null;
      if (!moved) { openNodeSheet(node); }
    };
    handle.addEventListener('pointerup', end);
    handle.addEventListener('pointercancel', end);
  }

  function drawEdges() {
    const svg = $('graphEdges');
    if (!svg || !graph) return;
    const stage = $('graphStage');
    const els = Array.from(stage.querySelectorAll('.graph-node'));
    const findEl = id => els.find(el => el.dataset.id === id);
    svg.replaceChildren();
    for (const edge of graph.edges) {
      const fromEl = findEl(edge.fromNodeId);
      const toEl = findEl(edge.toNodeId);
      if (!fromEl || !toEl) continue;
      const x1 = fromEl.offsetLeft + fromEl.offsetWidth;
      const y1 = fromEl.offsetTop + fromEl.offsetHeight / 2;
      const x2 = toEl.offsetLeft;
      const y2 = toEl.offsetTop + 30;
      const dx = Math.max(40, Math.abs(x2 - x1) * 0.5);
      const path = document.createElementNS('http://www.w3.org/2000/svg', 'path');
      path.setAttribute('d', 'M ' + x1 + ' ' + y1 + ' C ' + (x1 + dx) + ' ' + y1 + ', ' + (x2 - dx) + ' ' + y2 + ', ' + x2 + ' ' + y2);
      svg.append(path);
    }
  }

  function scheduleCompile() {
    clearTimeout(compileTimer);
    compileTimer = setTimeout(runCompile, 160);
  }

  function runCompile() {
    if (!host || !graph) return;
    const preview = $('graphPreview');
    const diag = $('graphDiag');
    try {
      const res = JSON.parse(String(host.compileGraph(JSON.stringify(graph))));
      preview.textContent = res.preview || '';
      const errs = Array.isArray(res.errors) ? res.errors : [];
      const warns = Array.isArray(res.warnings) ? res.warnings : [];
      const lines = [...errs.map(e => '错误：' + e), ...warns.map(w => '警告：' + w)];
      if (lines.length) {
        diag.hidden = false;
        diag.className = 'diy-diagnostics' + (errs.length ? ' err' : '');
        diag.textContent = lines.join('\n');
      } else {
        diag.hidden = true;
        diag.textContent = '';
      }
      const status = $('graphStatus');
      status.textContent = res.ok ? '编译通过' : '有错误';
      status.className = 'graph-tag' + (res.ok ? '' : ' bad');
    } catch (e) {
      diag.hidden = false;
      diag.className = 'diy-diagnostics err';
      diag.textContent = '节点图编译调用失败：' + e.message;
      $('graphStatus').textContent = '编译失败';
      $('graphStatus').className = 'graph-tag bad';
    }
  }

  function graphChanged(reRender) {
    if (reRender) renderGraph();
    scheduleCompile();
  }

  function closeSheets() {
    $('nodeSheet').hidden = true;
    $('actionPicker').hidden = true;
    selectedNodeId = null;
    if (graph) renderGraph();
  }

  function openNodeSheet(node) {
    selectedNodeId = node.id;
    renderGraph();
    $('actionPicker').hidden = true;
    const sheet = $('nodeSheet');
    const body = $('nodeSheetBody');
    body.replaceChildren();
    $('nodeSheetTitle').textContent = node.kind === 'action'
      ? '动作 · ' + actionTitle(node.op)
      : node.kind === 'bind' ? '取值节点' : node.kind === 'const' ? '常量节点' : '节点 ' + node.id;

    const addField = (labelText, inputEl) => {
      const label = document.createElement('label');
      label.className = 'node-field';
      const span = document.createElement('span');
      span.textContent = labelText;
      label.append(span, inputEl);
      body.append(label);
      return label;
    };

    if (node.kind === 'action') {
      const info = catalogByOp.get(node.op);
      const pins = info && info.pins ? info.pins : Object.keys(node.args || {}).map(name => ({ name, label: name, type: '', required: false }));
      for (const pin of pins) {
        const row = document.createElement('div');
        row.className = 'node-pin-row';
        const input = document.createElement('input');
        input.type = 'text';
        input.placeholder = (pin.label || pin.name) + (pin.type ? ' · ' + pin.type : '') + (pin.required ? '（必填）' : '');
        input.value = (node.args && node.args[pin.name] != null) ? node.args[pin.name] : '';
        input.addEventListener('change', () => {
          if (!node.args) node.args = {};
          if (input.value.trim() === '') delete node.args[pin.name];
          else node.args[pin.name] = input.value.trim();
          graphChanged(false);
        });
        const src = linkedSource(node.id, pin.name);
        const bindBtn = document.createElement('button');
        bindBtn.type = 'button';
        bindBtn.className = 'diy-btn';
        bindBtn.textContent = src ? '改绑' : '绑定';
        bindBtn.onclick = () => pickBindNodeForPin(node, pin.name);
        const clearBtn = document.createElement('button');
        clearBtn.type = 'button';
        clearBtn.className = 'diy-btn';
        clearBtn.textContent = src ? '解除' : '清空';
        clearBtn.onclick = () => {
          if (src) {
            graph.edges = graph.edges.filter(e => !(e.toNodeId === node.id && e.toPort === pin.name));
          } else {
            if (node.args) delete node.args[pin.name];
          }
          graphChanged(true);
          openNodeSheet(node);
        };
        row.append(input, bindBtn, clearBtn);
        body.append(row);
      }

      // 动作目录之外的额外参数（Mod 动作或自定义参数）
      const pinNames = new Set(pins.map(p => p.name));
      const extras = Object.keys(node.args || {}).filter(k => !pinNames.has(k));
      for (const key of extras) {
        const row = document.createElement('div');
        row.className = 'node-pin-row';
        const input = document.createElement('input');
        input.type = 'text';
        input.value = node.args[key] == null ? '' : node.args[key];
        input.addEventListener('change', () => {
          if (input.value.trim() === '') delete node.args[key];
          else node.args[key] = input.value.trim();
          graphChanged(false);
        });
        const tag = document.createElement('span');
        tag.className = 'diy-graph-hint';
        tag.textContent = key;
        const del = document.createElement('button');
        del.type = 'button';
        del.className = 'diy-btn';
        del.textContent = '删';
        del.onclick = () => { delete node.args[key]; graphChanged(true); openNodeSheet(node); };
        row.append(input, tag, del);
        body.append(row);
      }

      const addArgBtn = document.createElement('button');
      addArgBtn.type = 'button';
      addArgBtn.className = 'diy-btn';
      addArgBtn.textContent = '＋ 添加参数';
      addArgBtn.onclick = () => {
        const key = prompt('参数名（英文，如 target / amount）：');
        if (!key || !/^[A-Za-z_][A-Za-z0-9_]*$/.test(key.trim())) return;
        const val = prompt('参数值（如 enemyHq / 2 / true）：', '');
        if (val == null) return;
        if (!node.args) node.args = {};
        node.args[key.trim()] = val.trim();
        graphChanged(true);
        openNodeSheet(node);
      };
      body.append(addArgBtn);

      const condTitle = document.createElement('div');
      condTitle.className = 'graph-section-title';
      condTitle.textContent = '条件（可选：满足条件才执行本动作）';
      body.append(condTitle);
      const condRow = document.createElement('div');
      condRow.className = 'node-pin-row';
      const lhs = document.createElement('input');
      lhs.type = 'text'; lhs.placeholder = '左侧，如 $self'; lhs.value = node.condition ? (node.condition.lhs || '') : '';
      const opSel = document.createElement('select');
      for (const op of ['==', '!=', '>', '>=', '<', '<=']) {
        const o = document.createElement('option'); o.value = op; o.textContent = op; opSel.append(o);
      }
      opSel.value = node.condition ? (node.condition.op || '==') : '==';
      const rhs = document.createElement('input');
      rhs.type = 'text'; rhs.placeholder = '右侧，如 2'; rhs.value = node.condition ? (node.condition.rhs || '') : '';
      const syncCond = () => {
        if (!lhs.value.trim() && !rhs.value.trim()) { delete node.condition; }
        else node.condition = { lhs: lhs.value.trim(), op: opSel.value, rhs: rhs.value.trim() };
        graphChanged(false);
      };
      lhs.addEventListener('change', syncCond);
      opSel.addEventListener('change', syncCond);
      rhs.addEventListener('change', syncCond);
      condRow.append(lhs, opSel, rhs);
      body.append(condRow);
      if (node.rawCondition) {
        const note = document.createElement('div');
        note.className = 'diy-graph-hint';
        note.textContent = '复杂条件已原样保留：' + JSON.stringify(node.rawCondition);
        body.append(note);
      }
    } else if (node.kind === 'bind') {
      const keyInput = document.createElement('input');
      keyInput.type = 'text';
      keyInput.value = node.title || '';
      keyInput.placeholder = '绑定键名，如 v1 / target';
      keyInput.addEventListener('change', () => { node.title = keyInput.value.trim(); graphChanged(false); });
      addField('绑定键名', keyInput);
      const exprInput = document.createElement('textarea');
      exprInput.rows = 3;
      exprInput.value = node.op || '';
      exprInput.placeholder = '$self 或 $select(side=any;type=unit;count=1;pick=player)';
      exprInput.addEventListener('change', () => { node.op = exprInput.value.trim(); graphChanged(false); });
      addField('取值表达式', exprInput);
      const hint = document.createElement('div');
      hint.className = 'diy-graph-hint';
      hint.textContent = '常用：$self 自身 / $ownerSeat 己方座位 / $enemySeat 敌方座位 / $ownerHq / $enemyHq / $select(...) 选择器';
      body.append(hint);
    } else if (node.kind === 'const') {
      const valInput = document.createElement('input');
      valInput.type = 'text';
      valInput.value = node.op || '';
      valInput.placeholder = '字面值，如 2 / true / enemyHq';
      valInput.addEventListener('change', () => { node.op = valInput.value.trim(); graphChanged(false); });
      addField('常量值', valInput);
    } else {
      const note = document.createElement('div');
      note.className = 'diy-graph-hint';
      note.textContent = '控制节点：' + (node.op || '') + '（在节点图上保留原结构）';
      body.append(note);
    }

    const actions = document.createElement('div');
    actions.className = 'node-actions';
    if (node.kind === 'bind' || node.kind === 'const') {
      const linkBtn = document.createElement('button');
      linkBtn.type = 'button';
      linkBtn.className = 'diy-btn';
      linkBtn.textContent = '连接到动作…';
      linkBtn.onclick = () => pickActionForValue(node);
      actions.append(linkBtn);
    }
    const delBtn = document.createElement('button');
    delBtn.type = 'button';
    delBtn.className = 'diy-danger';
    delBtn.textContent = '删除节点';
    delBtn.onclick = () => {
      if (!confirm('删除节点 ' + node.id + '？')) return;
      graph.nodes = graph.nodes.filter(n => n.id !== node.id);
      graph.edges = graph.edges.filter(e => e.fromNodeId !== node.id && e.toNodeId !== node.id);
      selectedNodeId = null;
      $('nodeSheet').hidden = true;
      graphChanged(true);
    };
    actions.append(delBtn);
    body.append(actions);

    sheet.hidden = false;
  }

  function pickBindNodeForPin(node, pinName) {
    const sources = graph.nodes.filter(n => n.kind === 'bind' || n.kind === 'const');
    const lines = ['选择要绑定到引脚「' + pinName + '」的取值/常量节点：', '0 = 不绑定（使用字面值）'];
    sources.forEach((n, i) => {
      lines.push((i + 1) + ' = ' + (n.kind === 'bind' ? ('取值 ' + (n.title || n.id) + '：' + (n.op || '')) : ('常量：' + (n.op || ''))));
    });
    const answer = prompt(lines.join('\n'), '0');
    if (answer == null) return;
    const index = Number(answer);
    if (!Number.isFinite(index) || index < 0) return;
    graph.edges = graph.edges.filter(e => !(e.toNodeId === node.id && e.toPort === pinName));
    if (index > 0 && sources[index - 1]) {
      const src = sources[index - 1];
      if (src.kind === 'bind' && !src.title) src.title = pinName;
      graph.edges.push({ fromNodeId: src.id, fromPort: 'value', toNodeId: node.id, toPort: pinName });
    }
    graphChanged(true);
    openNodeSheet(node);
  }

  function pickActionForValue(src) {
    const actions = graph.nodes.filter(n => n.kind === 'action' && n.op);
    if (!actions.length) { toast('请先添加一个动作节点'); return; }
    const lines = ['选择要连接到的动作节点：', '0 = 取消'];
    actions.forEach((n, i) => lines.push((i + 1) + ' = ' + actionTitle(n.op) + '（' + n.id + '）'));
    const answer = prompt(lines.join('\n'), '0');
    if (answer == null) return;
    const index = Number(answer);
    if (!Number.isFinite(index) || index <= 0 || !actions[index - 1]) return;
    const target = actions[index - 1];
    const info = catalogByOp.get(target.op);
    const pins = info && info.pins ? info.pins.map(p => p.name) : Object.keys(target.args || {});
    let pinName = pins[0] || 'value';
    if (pins.length > 1) {
      const p = prompt('选择目标引脚：' + pins.join(' / '), pins[0]);
      if (p == null) return;
      pinName = p.trim() || pins[0];
    }
    if (src.kind === 'bind' && !src.title) src.title = pinName;
    graph.edges = graph.edges.filter(e => !(e.toNodeId === target.id && e.toPort === pinName));
    graph.edges.push({ fromNodeId: src.id, fromPort: 'value', toNodeId: target.id, toPort: pinName });
    graphChanged(true);
    openNodeSheet(src);
  }

  function openActionPicker() {
    const picker = $('actionPicker');
    const list = $('actionList');
    const search = $('actionSearch');
    picker.hidden = false;
    search.value = '';
    const renderList = () => {
      const q = search.value.trim().toLowerCase();
      list.replaceChildren();
      const items = catalog.filter(a => !q || (a.title || '').toLowerCase().includes(q) || (a.op || '').toLowerCase().includes(q));
      if (!items.length) {
        const empty = document.createElement('div');
        empty.className = 'diy-empty';
        empty.textContent = '没有匹配的动作。';
        list.append(empty);
        return;
      }
      for (const action of items.slice(0, 200)) {
        const btn = document.createElement('button');
        btn.type = 'button';
        btn.className = 'action-item';
        const name = document.createElement('span');
        name.textContent = action.title || action.op;
        const code = document.createElement('small');
        code.textContent = action.op;
        btn.append(name, code);
        btn.onclick = () => {
          picker.hidden = true;
          addActionNode(action);
        };
        list.append(btn);
      }
    };
    search.oninput = renderList;
    renderList();
  }

  function addActionNode(action) {
    const pos = nextFreePosition('action');
    const node = {
      id: nextNodeId('a'),
      kind: 'action',
      op: action.op,
      title: action.title || action.op,
      args: {},
      x: pos.x,
      y: pos.y,
    };
    graph.nodes.push(node);
    graphChanged(true);
    openNodeSheet(node);
  }

  function addBindNode() {
    const expr = prompt('取值表达式（如 $self / $enemyHq / $select(side=any;type=unit;count=1;pick=player)）：', '$self');
    if (expr == null || !expr.trim()) return;
    const key = prompt('绑定键名（英文，如 v1 / target）：', 'v' + (graph.nodes.filter(n => n.kind === 'bind').length + 1));
    if (key == null || !key.trim()) return;
    const pos = nextFreePosition('bind');
    const node = { id: nextNodeId('b'), kind: 'bind', op: expr.trim(), title: key.trim(), args: {}, x: pos.x, y: pos.y };
    graph.nodes.push(node);
    graphChanged(true);
    openNodeSheet(node);
  }

  function addConstNode() {
    const val = prompt('常量值（如 2 / true / enemyHq / "文本"）：', '2');
    if (val == null || !val.trim()) return;
    const pos = nextFreePosition('const');
    const node = { id: nextNodeId('c'), kind: 'const', op: val.trim(), title: '', args: {}, x: pos.x, y: pos.y };
    graph.nodes.push(node);
    graphChanged(true);
    openNodeSheet(node);
  }

  function applyGraph() {
    if (!host || typeof host.applyGraphToOrc !== 'function') { toast('当前宿主不支持节点图应用'); return; }
    const source = opts.getSource();
    try {
      const res = JSON.parse(String(host.applyGraphToOrc(source, JSON.stringify(graph))));
      if (!res.ok) {
        const diag = $('graphDiag');
        diag.hidden = false;
        diag.className = 'diy-diagnostics err';
        diag.textContent = (res.errors && res.errors.length ? res.errors.join('\n') : (res.error || '应用失败'));
        toast('应用失败：' + (res.error || '节点图有错误'));
        return;
      }
      opts.onApply(res.source);
      close();
    } catch (e) {
      toast('应用失败：' + e.message);
    }
  }

  function close() {
    clearTimeout(compileTimer);
    $('graphPanel').hidden = true;
    $('nodeSheet').hidden = true;
    $('actionPicker').hidden = true;
    selectedNodeId = null;
    graph = null;
    opts = null;
  }

  function bindUi() {
    $('graphBack').onclick = close;
    $('graphApply').onclick = applyGraph;
    $('nodeSheetClose').onclick = () => { $('nodeSheet').hidden = true; selectedNodeId = null; renderGraph(); };
    $('actionPickerClose').onclick = () => { $('actionPicker').hidden = true; };
    $('graphAddAction').onclick = openActionPicker;
    $('graphAddBind').onclick = addBindNode;
    $('graphAddConst').onclick = addConstNode;
    $('graphAutoLayout').onclick = () => { autoLayout(); graphChanged(true); };
  }

  function open(options) {
    opts = options;
    host = options.host;
    if (!host || typeof host.orcToGraph !== 'function') {
      toast('当前宿主不支持节点图（需要 .NET Android 宿主）');
      return;
    }
    try {
      loadCatalog();
      let res;
      try {
        res = JSON.parse(String(host.orcToGraph(options.getSource())));
      } catch (e) {
        toast('读取节点图失败：' + e.message);
        return;
      }
      if (!res || !res.ok) {
        toast('读取节点图失败：' + ((res && res.error) || '未知错误'));
        return;
      }
      graph = normalizeGraph(res.graph);
      if (graph.nodes.length && graph.nodes.every(n => !n.x && !n.y)) autoLayout();
      selectedNodeId = null;
      const active = document.activeElement;
      if (active && typeof active.blur === 'function') active.blur();
      const editor = $('editor');
      if (editor) editor.scrollTop = 0;
      try { window.scrollTo(0, 0); } catch (_) { }
      $('graphPanel').hidden = false;
      $('nodeSheet').hidden = true;
      $('actionPicker').hidden = true;
      $('graphTrigger').textContent = '触发：' + (graph.on || 'deploy') + (graph.oncePerTurn ? '（每回合一次）' : '');
      const status = $('graphStatus');
      if (res.representable === false) {
        status.textContent = '仅代码可编辑：' + (res.reason || '无法无损转图');
        status.className = 'graph-tag bad';
      } else {
        status.textContent = '就绪';
        status.className = 'graph-tag';
      }
      renderGraph();
      $('graphCanvas').scrollLeft = 0;
      $('graphCanvas').scrollTop = 0;
      runCompile();
    } catch (e) {
      $('graphPanel').hidden = true;
      toast('打开节点图失败：' + (e && e.message ? e.message : e));
    }
  }

  bindUi();
  window.OrcMobileGraph = { open };
})();
