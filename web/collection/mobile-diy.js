(function () {
  const STORE_KEY = 'orc.mobile.diy.cards.v1';
  const $ = id => document.getElementById(id);
  let cards = loadCards();
  let editing = null;
  let sourceManual = false;
  let toastTimer = 0;

  function loadCards() {
    try {
      const raw = localStorage.getItem(STORE_KEY);
      const list = raw ? JSON.parse(raw) : [];
      return Array.isArray(list) ? list : [];
    } catch (_) { return []; }
  }
  function saveCards() {
    try { localStorage.setItem(STORE_KEY, JSON.stringify(cards)); }
    catch (_) { toast('本地存储不可用，本次修改仅在当前页面有效'); }
  }
  function toast(text) {
    const el = $('toast');
    el.textContent = text;
    el.hidden = false;
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => { el.hidden = true; }, 2200);
  }
  function esc(s) {
    return String(s == null ? '' : s).replace(/\\/g, '\\\\').replace(/"/g, '\\"').replace(/\r/g, '\\r').replace(/\n/g, '\\n');
  }
  function splitList(s) {
    return String(s || '').split(/[,，;；\s]+/).map(x => x.trim()).filter(Boolean);
  }
  function parseKeywords(s) {
    return splitList(s).map(token => {
      const i = token.indexOf(':');
      if (i < 0) {
        const j = token.indexOf('：');
        if (j < 0) return { key: token, value: null };
        return { key: token.slice(0, j).trim(), value: token.slice(j + 1).trim() || null };
      }
      return { key: token.slice(0, i).trim(), value: token.slice(i + 1).trim() || null };
    }).filter(k => /^[A-Za-z_][A-Za-z0-9_]*$/.test(k.key));
  }
  function num(v, fallback) {
    const n = Number(v);
    return Number.isFinite(n) ? Math.trunc(n) : fallback;
  }
  function cardClass(type) {
    if (type === 'counter') return 'CountermeasureCard';
    if (type === 'order') return 'OrderCard';
    return 'UnitCard';
  }
  function buildSource(c) {
    const cls = cardClass(c.type);
    const lines = ['using Kards.Core;'];
    if (c.type === 'unit') lines.push('using Kards.Core.Keywords;');
    lines.push('');
    lines.push(cls + '.id = "' + esc(c.id) + '";');
    lines.push(cls + '.name = "' + esc(c.name) + '";');
    if (c.nameEn) lines.push(cls + '.nameEn = "' + esc(c.nameEn) + '";');
    lines.push(cls + '.cost = ' + num(c.cost, 1) + ';');
    if (c.faction) lines.push(cls + '.faction = "' + esc(c.faction) + '";');
    if (c.rarity) lines.push(cls + '.rarity = "' + esc(c.rarity) + '";');
    if (c.set) lines.push(cls + '.set = "' + esc(c.set) + '";');
    if (c.type === 'unit') {
      lines.push(cls + '.operationCost = ' + num(c.opCost, 0) + ';');
      lines.push(cls + '.attack = ' + num(c.attack, 2) + ';');
      lines.push(cls + '.defense = ' + Math.max(1, num(c.defense, 2)) + ';');
      const types = splitList(c.unitTypes);
      lines.push(cls + '.unitTypes = [' + (types.length ? types : ['infantry']).map(t => '"' + esc(t) + '"').join(', ') + '];');
      const kws = parseKeywords(c.keywords);
      if (kws.length) {
        lines.push(cls + '.keywords = [' + kws.map(k => k.value === null ? '{ ' + k.key + ' }' : '{ ' + k.key + ': ' + esc(k.value) + ' }').join(', ') + '];');
      }
    }
    if (c.text) lines.push(cls + '.text = "' + esc(c.text) + '";');
    if (c.textEn) lines.push(cls + '.textEn = "' + esc(c.textEn) + '";');
    lines.push('');
    const defaultBody = c.type === 'unit' ? 'void Deploy()\n{\n    \n}' : 'void Play()\n{\n    \n}';
    lines.push((c.body || '').trim() || defaultBody);
    return lines.join('\n') + '\n';
  }
  function readForm() {
    const type = $('fType').value;
    const card = {
      id: $('fId').value.trim(),
      name: $('fName').value.trim(),
      nameEn: $('fNameEn').value.trim(),
      type,
      cost: num($('fCost').value, 1),
      faction: $('fFaction').value.trim(),
      rarity: $('fRarity').value,
      opCost: num($('fOpCost').value, 0),
      attack: num($('fAttack').value, 2),
      defense: num($('fDefense').value, 2),
      unitTypes: $('fUnitTypes').value.trim(),
      keywords: $('fKeywords').value.trim(),
      text: $('fText').value.trim(),
      textEn: $('fTextEn').value.trim(),
      body: $('fBody').value,
      updatedAt: Date.now(),
    };
    return card;
  }
  function writeForm(c) {
    $('fType').value = c.type || 'unit';
    $('fId').value = c.id || '';
    $('fName').value = c.name || '';
    $('fNameEn').value = c.nameEn || '';
    $('fCost').value = c.cost == null ? 1 : c.cost;
    $('fFaction').value = c.faction || 'Soviet';
    $('fRarity').value = c.rarity || 'Standard';
    $('fOpCost').value = c.opCost == null ? 0 : c.opCost;
    $('fAttack').value = c.attack == null ? 2 : c.attack;
    $('fDefense').value = c.defense == null ? 2 : c.defense;
    $('fUnitTypes').value = c.unitTypes || 'infantry';
    $('fKeywords').value = c.keywords || '';
    $('fText').value = c.text || '';
    $('fTextEn').value = c.textEn || '';
    $('fBody').value = c.body || (c.type === 'unit' ? 'void Deploy()\n{\n    \n}' : 'void Play()\n{\n    \n}');
    syncTypeVisibility();
    updatePreview();
  }
  function syncTypeVisibility() {
    const unit = $('fType').value === 'unit';
    $('unitStats').hidden = !unit;
    $('unitTypesRow').hidden = !unit;
    $('keywordsRow').hidden = !unit;
  }
  function updatePreview() {
    const card = readForm();
    $('sourcePreview').textContent = buildSource(card);
    if (!sourceManual) {
      $('editorTitle').textContent = card.name || '编辑卡牌';
    }
  }
  function renderList() {
    const list = $('cardList');
    list.replaceChildren();
    $('diyCount').textContent = cards.length ? '本地共 ' + cards.length + ' 张' : '';
    $('emptyList').hidden = cards.length > 0;
    for (const card of cards) {
      const row = document.createElement('div');
      row.className = 'diy-card';
      const main = document.createElement('div');
      main.className = 'diy-card-main';
      const name = document.createElement('div');
      name.className = 'diy-card-name';
      name.textContent = (card.name || card.id || '未命名') + '  ·  ' + (card.type === 'unit' ? '单位' : card.type === 'order' ? '指令' : '反制');
      const sub = document.createElement('div');
      sub.className = 'diy-card-sub';
      sub.textContent = card.id + '  ·  费用 ' + card.cost + (card.type === 'unit' ? '  ·  ' + card.attack + '/' + card.defense : '') + (card.text ? '  ·  ' + card.text : '');
      main.append(name, sub);
      main.onclick = () => openEditor(card);
      const actions = document.createElement('div');
      actions.className = 'diy-card-actions';
      const exp = document.createElement('button');
      exp.className = 'diy-btn';
      exp.type = 'button';
      exp.textContent = '导出';
      exp.onclick = () => exportCard(card);
      actions.append(exp);
      row.append(main, actions);
      list.append(row);
    }
  }
  function openEditor(card) {
    editing = card ? Object.assign({}, card) : null;
    sourceManual = false;
    writeForm(editing || newCard());
    $('editorTitle').textContent = (editing && editing.name) || '新建卡牌';
    $('editorMsg').textContent = '';
    $('diagnostics').hidden = true;
    $('deleteCard').hidden = !editing;
    $('editor').hidden = false;
    window.scrollTo(0, 0);
  }
  function closeEditor() {
    $('editor').hidden = true;
    editing = null;
    renderList();
  }
  function newCard() {
    const stamp = Date.now().toString(36);
    return {
      id: 'diy_' + stamp,
      name: '',
      nameEn: '',
      type: 'unit',
      cost: 1,
      faction: 'Soviet',
      rarity: 'Standard',
      opCost: 0,
      attack: 2,
      defense: 2,
      unitTypes: 'infantry',
      keywords: '',
      text: '',
      textEn: '',
      body: 'void Deploy()\n{\n    \n}',
      set: 'DIY',
    };
  }
  function validate(card) {
    if (!/^[A-Za-z0-9_]+$/.test(card.id)) return '卡牌 ID 只能包含英文字母、数字和下划线';
    if (!card.name) return '请填写卡牌名称';
    if (!['unit', 'order', 'counter'].includes(card.type)) return '卡牌类型无效';
    if (cards.some(c => c.id === card.id && (!editing || c.id !== editing.id))) return '已存在同 ID 的卡牌：' + card.id;
    return '';
  }
  function saveCurrent() {
    const card = readForm();
    const err = validate(card);
    if (err) { $('editorMsg').textContent = err; return; }
    const oldId = editing ? editing.id : '';
    const source = buildSource(card);
    const host = nativeHost();
    if (host && typeof host.saveDiyCard === 'function') {
      try {
        const res = JSON.parse(String(host.saveDiyCard(card.id, source, oldId)));
        if (!res.ok) {
          $('editorMsg').textContent = '保存到工作区失败：' + (res.error || '未知错误');
          return;
        }
        card._fileName = res.fileName || (card.id + '.orcard');
      } catch (e) {
        $('editorMsg').textContent = '保存到工作区失败：' + e.message;
        return;
      }
    }
    card._source = source;
    const index = editing ? cards.findIndex(c => c.id === editing.id) : -1;
    if (index >= 0) cards[index] = card; else cards.push(card);
    editing = card;
    $('deleteCard').hidden = false;
    saveCards();
    $('editorMsg').textContent = host && typeof host.saveDiyCard === 'function'
      ? '已保存到手机工作区，可直接用于对战。'
      : '已保存到手机本地。';
    toast('已保存：' + card.name);
    updatePreview();
  }
  function deleteCurrent() {
    if (!editing) return;
    if (!confirm('确认删除本地 DIY 卡牌「' + (editing.name || editing.id) + '」？')) return;
    const host = nativeHost();
    if (host && typeof host.deleteDiyCard === 'function') {
      try {
        const res = JSON.parse(String(host.deleteDiyCard(editing.id)));
        if (!res.ok) {
          $('editorMsg').textContent = '删除失败：' + (res.error || '未知错误');
          return;
        }
      } catch (e) {
        $('editorMsg').textContent = '删除失败：' + e.message;
        return;
      }
    }
    cards = cards.filter(c => c.id !== editing.id);
    saveCards();
    toast('已删除');
    closeEditor();
  }
  function initCardsFromHost() {
    const host = nativeHost();
    if (!host || typeof host.listDiyCards !== 'function') { renderList(); return; }
    try {
      const res = JSON.parse(String(host.listDiyCards()));
      const remote = Array.isArray(res.cards) ? res.cards : [];
      const byId = new Map();
      for (const item of remote) {
        try {
          const card = parseImported(item.source || '', item.fileName || ((item.id || 'card') + '.orcard'));
          if (item.id) card.id = item.id;
          card._fileName = item.fileName || ((card.id || 'card') + '.orcard');
          card._source = item.source || '';
          byId.set(card.id, card);
        } catch (_) { /* skip broken file */ }
      }
      // 把旧版只存在 localStorage 的卡迁移到移动工作区，使其可被 BuildRuntimePack 收录进对战。
      for (const local of cards) {
        if (!local || !local.id || byId.has(local.id)) continue;
        try {
          const src = buildSource(local);
          const saved = JSON.parse(String(host.saveDiyCard(local.id, src, '')));
          if (saved && saved.ok) {
            const card = Object.assign({}, local);
            card._fileName = saved.fileName || (local.id + '.orcard');
            card._source = src;
            byId.set(card.id, card);
          }
        } catch (_) { /* keep local copy */ }
      }
      cards = Array.from(byId.values());
      saveCards();
    } catch (_) { /* fall back to local list */ }
    renderList();
  }
  function nativeHost() {
    if (window.OrcHost && typeof window.OrcHost === 'object') return window.OrcHost;
    if (window.OrcAndroid && typeof window.OrcAndroid === 'object') return window.OrcAndroid;
    return null;
  }
  function saveTextFile(filename, content, mime) {
    const host = nativeHost();
    if (host && typeof host.saveFile === 'function') {
      try {
        const path = String(host.saveFile(filename, content));
        toast(path.indexOf('失败') >= 0 ? path : '已保存到：' + path);
        return;
      } catch (e) { /* fall through to browser download */ }
    }
    try {
      const blob = new Blob([content], { type: mime || 'text/plain;charset=utf-8' });
      const a = document.createElement('a');
      a.href = URL.createObjectURL(blob);
      a.download = filename;
      document.body.append(a);
      a.click();
      setTimeout(() => { URL.revokeObjectURL(a.href); a.remove(); }, 500);
      toast('已导出：' + filename);
    } catch (_) {
      toast('当前环境无法直接下载，请使用「复制源码」');
    }
  }
  function exportCard(card) {
    const src = buildSource(card);
    saveTextFile((card.id || 'diy_card') + '.orcard', src, 'text/plain;charset=utf-8');
  }
  function copyCurrent() {
    const src = buildSource(readForm());
    const host = nativeHost();
    if (host && typeof host.copyText === 'function') {
      host.copyText(src);
      toast('已复制源码到剪贴板');
      return;
    }
    if (navigator.clipboard && navigator.clipboard.writeText) {
      navigator.clipboard.writeText(src).then(() => toast('已复制源码到剪贴板'), () => fallbackCopy(src));
    } else {
      fallbackCopy(src);
    }
  }
  function fallbackCopy(text) {
    const ta = document.createElement('textarea');
    ta.value = text;
    document.body.append(ta);
    ta.select();
    try { document.execCommand('copy'); toast('已复制源码到剪贴板'); }
    catch (_) { toast('复制失败，请展开源码手动复制'); }
    ta.remove();
  }
  function fmtDiag(d) {
    return '第 ' + (d.line || '?') + ' 行' + (d.column ? ':' + d.column : '') + ' [' + (d.code || 'error') + '] ' + (d.message || '');
  }
  function validateCurrent() {
    const src = buildSource(readForm());
    const box = $('diagnostics');
    const host = nativeHost();
    if (!host || typeof host.validateOrc !== 'function') {
      box.hidden = false;
      box.className = 'diy-diagnostics err';
      box.textContent = '当前宿主没有接入本地 Orc 编译器（需要 .NET Android 宿主）。';
      return;
    }
    try {
      const res = JSON.parse(String(host.validateOrc(src)));
      const diags = Array.isArray(res.diagnostics) ? res.diagnostics : [];
      box.hidden = false;
      if (res.ok) {
        const warnings = diags.filter(d => d.severity === 'warning');
        box.className = 'diy-diagnostics ok';
        box.textContent = '校验通过：Orc 源码可编译。' + (warnings.length ? '\n警告：\n' + warnings.map(fmtDiag).join('\n') : '');
        $('editorMsg').textContent = '校验通过';
      } else {
        const errors = diags.filter(d => d.severity !== 'warning');
        box.className = 'diy-diagnostics err';
        box.textContent = (errors.length ? errors : diags).map(fmtDiag).join('\n') || '校验失败';
        $('editorMsg').textContent = '校验发现 ' + errors.length + ' 个错误';
      }
    } catch (e) {
      box.hidden = false;
      box.className = 'diy-diagnostics err';
      box.textContent = '校验调用失败：' + e.message;
    }
  }
  function pasteImport() {
    const text = prompt('粘贴 .orcard 源码或 JSON：');
    if (!text || !text.trim()) return;
    const card = parseImported(text, 'pasted.orcard');
    editing = null;
    sourceManual = true;
    openEditor(card);
    $('editorMsg').textContent = '已载入粘贴内容，请检查后点「保存」加入本地。';
  }
  function parseImported(text, fileName) {
    const baseName = (fileName || '').replace(/\.[^.]+$/, '');
    let card = newCard();
    card.id = baseName || card.id;
    card.name = baseName || '导入卡牌';
    card.body = 'void Deploy()\n{\n    \n}';
    card.set = 'DIY';
    const trimmed = (text || '').trim();
    if (trimmed.startsWith('{')) {
      try {
        const json = JSON.parse(trimmed);
        const head = json.head || json;
        card.id = String(head.id || card.id);
        card.name = String(head.name || card.name);
        card.nameEn = String(head.nameEn || '');
        card.type = head.type === 'order' ? 'order' : head.type === 'counter' ? 'counter' : 'unit';
        card.cost = num(head.cost, 1);
        card.faction = String(head.faction || 'Soviet');
        card.rarity = String(head.rarity || 'Standard');
        card.opCost = num(head.opCost ?? head.operationCost, 0);
        card.attack = num(head.attack, 2);
        card.defense = num(head.defense, 2);
        card.unitTypes = Array.isArray(head.unitTypes) ? head.unitTypes.join(',') : (head.unitTypes || 'infantry');
        card.keywords = Array.isArray(head.keywords) ? head.keywords.join(', ') : (head.keywords || '');
        card.text = String(head.text || '');
        card.textEn = String(head.textEn || '');
        card.set = String(head.set || 'DIY');
        const eff = json.effect || (Array.isArray(json.effects) ? json.effects[0] : null);
        if (eff && eff.body) {
          card.body = (card.type === 'unit' ? 'void Deploy()\n{\n' : 'void Play()\n{\n') + '    ' + String(eff.body).replace(/\n/g, '\n    ') + '\n}';
        }
        return card;
      } catch (_) { /* treat as source */ }
    }
    const stringProps = ['id', 'name', 'nameEn', 'faction', 'rarity', 'text', 'textEn', 'set'];
    for (const prop of stringProps) {
      const m = trimmed.match(new RegExp('(?:UnitCard|OrderCard|CountermeasureCard)\\.' + prop + '\\s*=\\s*"((?:\\\\.|[^"])*)"'));
      if (m) card[prop] = m[1].replace(/\\"/g, '"').replace(/\\n/g, '\n').replace(/\\\\/g, '\\');
    }
    const typeMatch = trimmed.match(/\b(UnitCard|OrderCard|CountermeasureCard)\./);
    if (typeMatch) card.type = typeMatch[1] === 'OrderCard' ? 'order' : typeMatch[1] === 'CountermeasureCard' ? 'counter' : 'unit';
    const numProps = [['cost', 'cost'], ['operationCost', 'opCost'], ['attack', 'attack'], ['defense', 'defense']];
    for (const [prop, key] of numProps) {
      const m = trimmed.match(new RegExp('(?:UnitCard|OrderCard|CountermeasureCard)\\.' + prop + '\\s*=\\s*(-?\\d+)'));
      if (m) card[key] = Number(m[1]);
    }
    const typesMatch = trimmed.match(/\.unitTypes\s*=\s*\[([^\]]*)\]/);
    if (typesMatch) {
      card.unitTypes = typesMatch[1].split(',').map(x => x.trim().replace(/^["']|["']$/g, '')).filter(Boolean).join(',') || 'infantry';
    }
    const kwMatch = trimmed.match(/\.keywords\s*=\s*\[([\s\S]*?)\];/);
    if (kwMatch) {
      const kws = [];
      const re = /\{\s*([A-Za-z_][A-Za-z0-9_]*)\s*(?::\s*("?[^},"']+"?))?\s*\}/g;
      let m;
      while ((m = re.exec(kwMatch[1]))) {
        kws.push(m[2] ? m[1] + ': ' + m[2].replace(/^["']|["']$/g, '') : m[1]);
      }
      if (kws.length) card.keywords = kws.join(', ');
      else card.keywords = kwMatch[1].split(',').map(x => x.trim().replace(/^Keywords\./, '').replace(/^["']|["']$/g, '')).filter(Boolean).join(', ');
    }
    const bodyIndex = trimmed.search(/\n\s*void\s+[A-Za-z_][A-Za-z0-9_]*\s*\(/);
    if (bodyIndex >= 0) card.body = trimmed.slice(bodyIndex).trim();
    else if (card.type !== 'unit' && card.body.startsWith('void Deploy')) card.body = 'void Play()\n{\n    \n}';
    return card;
  }
  function importFile(file) {
    if (!file) return;
    const reader = new FileReader();
    reader.onload = () => {
      try {
        const card = parseImported(String(reader.result || ''), file.name);
        editing = null;
        sourceManual = true;
        openEditor(card);
        $('editorMsg').textContent = '已载入 ' + file.name + '，请检查后点「保存」加入本地。';
      } catch (e) {
        toast('导入失败：' + e.message);
      }
    };
    reader.onerror = () => toast('读取文件失败');
    reader.readAsText(file, 'utf-8');
  }

  function bind() {
    $('newCard').onclick = () => openEditor(null);
    $('closeEditor').onclick = closeEditor;
    $('saveCard').onclick = saveCurrent;
    $('deleteCard').onclick = deleteCurrent;
    $('validateCard').onclick = validateCurrent;
    $('pasteImport').onclick = pasteImport;
    $('exportCard').onclick = () => exportCard(readForm());
    $('copyCard').onclick = copyCurrent;
    $('openGraph').onclick = () => {
      if (!window.OrcMobileGraph) { toast('节点图模块未加载'); return; }
      window.OrcMobileGraph.open({
        host: nativeHost(),
        getSource: () => buildSource(readForm()),
        onApply: newSource => {
          const old = editing || {};
          const parsed = parseImported(newSource, (old._fileName || (old.id || 'card') + '.orcard'));
          if (old._fileName) parsed._fileName = old._fileName;
          parsed._source = newSource;
          editing = parsed;
          sourceManual = true;
          writeForm(parsed);
          $('deleteCard').hidden = false;
          $('editorMsg').textContent = '已应用节点图到效果函数，记得点「保存」。';
          toast('节点图已写入卡牌');
        },
        toast,
      });
    };
    $('importFile').onchange = e => { importFile(e.target.files && e.target.files[0]); e.target.value = ''; };
    $('exportAll').onclick = () => saveTextFile('orc-mobile-diy-cards.json', JSON.stringify(cards, null, 2), 'application/json;charset=utf-8');
    for (const id of ['fType', 'fId', 'fName', 'fNameEn', 'fCost', 'fFaction', 'fRarity', 'fOpCost', 'fAttack', 'fDefense', 'fUnitTypes', 'fKeywords', 'fText', 'fTextEn', 'fBody']) {
      const el = $(id);
      el.addEventListener('input', () => {
        if (id === 'fType') { syncTypeVisibility(); }
        if (id === 'fBody') { sourceManual = true; }
        updatePreview();
      });
      el.addEventListener('change', () => { if (id === 'fType') syncTypeVisibility(); updatePreview(); });
    }
    initCardsFromHost();
  }

  window.orcLeaveDeck = function () {
    if (!$('editor').hidden) { closeEditor(); return false; }
    location.href = 'OrC-Mobile.html';
    return false;
  };

  bind();
})();
