(function () {
  const $ = id => document.getElementById(id);
  const LOCAL_DECK_KEY = 'orc.collection.decks.v1';
  let host = null;
  let snapshot = null;
  let pollTimer = 0;
  let battleActive = false;
  let lastPlayerDeck = null;
  let lastOpponentDeck = null;
  let selectedHandUid = null;
  let selectedUnitUid = null;
  let resultShown = false;
  let overlayMode = null; // 'host' | 'order' | null
  let shownTargetKey = '';
  let lastRaw = '';
  let toastTimer = 0;
  let onlineRole = 'local'; // 'local' | 'host' | 'guest'
  let selectedDeckIds = null;
  let selectedDeckName = '';
  let onlinePollTimer = 0;

  function nativeHost() {
    if (window.OrcHost && typeof window.OrcHost === 'object') return window.OrcHost;
    return null;
  }

  function toast(text) {
    const el = $('btToast');
    el.textContent = text;
    el.hidden = false;
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => { el.hidden = true; }, 2400);
  }

  function setMsg(text) {
    $('battleMsg').textContent = text || '';
  }

  function obscured(card) {
    return !!(card && snapshot?.actions?.fogged && (card.ownerSide === 'enemy' || card.zone === 'frontline'));
  }

  function cardName(card) {
    if (obscured(card)) return '战争迷雾';
    if (!card) return '未知卡牌';
    const d = card.definition || {};
    if (d.name) return d.name;
    if (d.nameEn) return d.nameEn;
    if (card.cardId) return card.cardId;
    if (card.isHq) return card.ownerSide === 'enemy' ? '敌方总部' : '我方总部';
    return '未知卡牌';
  }

  function cardType(card) {
    return (card && card.definition && card.definition.cardType) || '';
  }

  function cardStats(card) {
    if (obscured(card)) return '不可见';
    if (!card) return '';
    if (card.isHq) return '耐久 ' + (card.health != null ? card.health : '?');
    const parts = [];
    if (card.effectiveAttack != null) parts.push('攻 ' + card.effectiveAttack);
    if (card.effectiveDefense != null) parts.push('防 ' + card.effectiveDefense);
    if (card.effectiveCost != null && card.zone === 'hand') parts.push('费 ' + card.effectiveCost);
    return parts.join(' / ');
  }

  function parseHost(fn) {
    if (!host || typeof host[fn] !== 'function') return null;
    try { return JSON.parse(String(host[fn].apply(host, Array.prototype.slice.call(arguments, 1)))); }
    catch (_) { return null; }
  }

  // ── 牌组选择 ──────────────────────────────────────────────

  function loadDecks() {
    const list = $('deckList');
    list.replaceChildren();
    if (!host || typeof host.startMatch !== 'function') {
      $('setupMsg').textContent = '当前宿主未接入本地对战引擎（需要在 .NET Android 手机 App 中打开）。';
      $('quickStart').disabled = true;
      return;
    }
    $('quickStart').disabled = false;
    const map = new Map();
    const res = parseHost('getDecks');
    if (res && res.ok && Array.isArray(res.decks)) {
      for (const d of res.decks) {
        if (!d || !d.name) continue;
        map.set(d.name, { name: d.name, cardIds: Array.isArray(d.cardIds) ? d.cardIds : [], source: '工作区' });
      }
    }
    try {
      const raw = localStorage.getItem(LOCAL_DECK_KEY);
      const local = raw ? JSON.parse(raw) : [];
      if (Array.isArray(local)) {
        for (const d of local) {
          if (!d || !d.name) continue;
          const ids = Array.isArray(d.cardIds) ? d.cardIds : [];
          if (!map.has(d.name)) map.set(d.name, { name: d.name, cardIds: ids, source: '本机' });
        }
      }
    } catch (_) { /* ignore */ }
    const decks = Array.from(map.values());
    if (!decks.length) {
      const empty = document.createElement('div');
      empty.className = 'bt-hint';
      empty.textContent = '还没有保存的牌组。可以点「快速开始」使用默认牌组，或到「收藏与组牌」创建牌组后再回来。';
      list.append(empty);
      return;
    }
    for (const deck of decks) {
      const row = document.createElement('div');
      row.className = 'bt-deck';
      const info = document.createElement('div');
      info.className = 'bt-deck-info';
      const name = document.createElement('div');
      name.className = 'bt-deck-name';
      name.textContent = deck.name;
      const sub = document.createElement('div');
      sub.className = 'bt-deck-sub';
      const unique = new Set(deck.cardIds).size;
      sub.textContent = deck.source + ' · ' + deck.cardIds.length + ' 张 / ' + unique + ' 种';
      info.append(name, sub);
      const start = document.createElement('button');
      start.type = 'button';
      start.className = 'bt-primary';
      start.textContent = '开始对战';
      start.onclick = () => { selectDeck(deck); startMatch(deck.cardIds, null); };
      row.append(info, start);
      row.onclick = () => selectDeck(deck);
      if (selectedDeckName === deck.name) row.classList.add('selected');
      list.append(row);
    }
  }

  function selectDeck(deck) {
    selectedDeckIds = Array.isArray(deck.cardIds) ? deck.cardIds.slice() : null;
    selectedDeckName = deck.name || '';
    const list = $('deckList');
    if (list) {
      const rows = list.querySelectorAll('.bt-deck');
      for (const el of rows) {
        const nameEl = el.querySelector('.bt-deck-name');
        el.classList.toggle('selected', !!nameEl && nameEl.textContent === selectedDeckName);
      }
    }
    setOnlineMsg('已选择牌组：' + selectedDeckName);
  }

  function setOnlineMsg(text) {
    const el = $('onlineMsg');
    if (el) el.textContent = text || '';
  }

  function stopOnlineWait() {
    if (onlinePollTimer) { clearInterval(onlinePollTimer); onlinePollTimer = 0; }
  }

  // ── 开局与轮询 ──────────────────────────────────────────────

  function startMatch(playerIds, opponentIds) {
    if (!host || typeof host.startMatch !== 'function') { toast('当前宿主不支持本地对战'); return; }
    lastPlayerDeck = playerIds && playerIds.length ? playerIds.slice() : null;
    lastOpponentDeck = opponentIds && opponentIds.length ? opponentIds.slice() : null;
    $('setupMsg').textContent = '正在准备对局（加载规则包与 DIY 卡牌）…';
    $('quickStart').disabled = true;
    setTimeout(() => {
      let res = null;
      try {
        res = JSON.parse(String(host.startMatch(
          lastPlayerDeck ? JSON.stringify(lastPlayerDeck) : '',
          lastOpponentDeck ? JSON.stringify(lastOpponentDeck) : '')));
      } catch (e) {
        res = { ok: false, error: e.message };
      }
      $('quickStart').disabled = false;
      if (!res || !res.ok) {
        $('setupMsg').textContent = '开局失败：' + ((res && res.error) || '未知错误');
        return;
      }
      $('setupMsg').textContent = '';
      onlineRole = 'local';
      enterBattle(res);
    }, 40);
  }

  function enterBattle(initialSnap) {
    $('setupView').hidden = true;
    $('battleView').hidden = false;
    $('btMenu').hidden = false;
    battleActive = true;
    resultShown = false;
    selectedHandUid = null;
    selectedUnitUid = null;
    overlayMode = null;
    shownTargetKey = '';
    lastRaw = '';
    closeTargetOverlay();
    $('resultOverlay').hidden = true;
    if (initialSnap) applySnapshot(initialSnap);
    if (!pollTimer) pollTimer = setInterval(pollTick, 220);
  }

  function pollTick() {
    if (!battleActive || !host) return;
    try {
      let raw;
      if (onlineRole === 'guest') {
        if (typeof host.netState !== 'function') return;
        raw = String(host.netState());
      } else {
        if (typeof host.matchTick !== 'function') return;
        raw = String(host.matchTick(0.25));
      }
      if (raw === lastRaw) return;
      lastRaw = raw;
      applySnapshot(JSON.parse(raw));
    } catch (_) { /* ignore transient bridge error */ }
  }

  function leaveBattle() {
    battleActive = false;
    stopOnlineWait();
    if (pollTimer) { clearInterval(pollTimer); pollTimer = 0; }
    closeTargetOverlay();
    $('resultOverlay').hidden = true;
    if (host) {
      try {
        if (onlineRole === 'guest' && typeof host.netLeave === 'function') host.netLeave();
        else if (typeof host.matchDispose === 'function') host.matchDispose();
      } catch (_) { }
    }
    onlineRole = 'local';
    $('onlineBox').hidden = true;
    $('onlineMsg').textContent = '';
    $('battleView').hidden = true;
    $('btMenu').hidden = true;
    $('setupView').hidden = false;
    selectedHandUid = null;
    selectedUnitUid = null;
    snapshot = null;
    lastRaw = '';
    loadDecks();
  }

  function sendCommand(cmd) {
    if (!host) return;
    const isGuest = onlineRole === 'guest';
    const fn = isGuest ? 'netCommand' : 'matchCommand';
    if (typeof host[fn] !== 'function') return;
    if (snapshot && snapshot.busy) { setMsg('请等待当前动作完成…'); return; }
    let res = null;
    try { res = JSON.parse(String(host[fn](JSON.stringify(cmd)))); }
    catch (e) { setMsg('指令失败：' + e.message); return; }
    selectedHandUid = null;
    selectedUnitUid = null;
    if (overlayMode === 'order') closeTargetOverlay();
    applySnapshot(res);
  }

  // ── 局域网联机（主机/客端） ──────────────────────────────────

  function startHost() {
    if (!host || typeof host.netHostStart !== 'function') { setOnlineMsg('当前宿主不支持联机（请在手机 App 内使用）。'); return; }
    stopOnlineWait();
    setOnlineMsg('正在创建房间（加载规则包与 DIY 卡牌）…');
    setTimeout(() => {
      let res = null;
      try { res = JSON.parse(String(host.netHostStart(selectedDeckIds ? JSON.stringify(selectedDeckIds) : '', 0))); }
      catch (e) { res = { ok: false, error: e.message }; }
      if (!res || !res.ok) { setOnlineMsg('创建房间失败：' + ((res && res.error) || '未知错误')); return; }
      onlineRole = 'host';
      $('onlineBox').hidden = false;
      $('onlineTitle').textContent = '等待客端加入 · 房间码 ' + (res.roomCode || '');
      const endpoints = Array.isArray(res.endpoints) ? res.endpoints : [];
      $('onlineInfo').textContent = '请让另一方在「加入房间」填写地址：' + (endpoints.length ? endpoints.join('  或  ') : ('127.0.0.1:' + res.port))
        + '（端口 ' + res.port + '）';
      setOnlineMsg('');
      onlinePollTimer = setInterval(pollHostWaiting, 600);
    }, 40);
  }

  function pollHostWaiting() {
    if (onlineRole !== 'host' || battleActive || !host || typeof host.netHostState !== 'function') return;
    let st = null;
    try { st = JSON.parse(String(host.netHostState())); } catch (_) { return; }
    if (!st) return;
    if (st.error) setOnlineMsg(st.error);
    if (st.status === 'playing' && st.started) {
      stopOnlineWait();
      $('onlineBox').hidden = true;
      $('onlineMsg').textContent = '';
      toast('客端已加入：' + (st.guestName || '客端'));
      enterBattle(null);
      return;
    }
    if (st.status === 'disconnected') {
      stopOnlineWait();
      setOnlineMsg('客端已断开连接。');
    }
  }

  function startJoin() {
    if (!host || typeof host.netJoin !== 'function') { setOnlineMsg('当前宿主不支持联机（请在手机 App 内使用）。'); return; }
    const addr = ($('joinAddress').value || '').trim();
    if (!addr) { setOnlineMsg('请填写主机地址（如 192.168.1.5:51234）。'); return; }
    const parts = addr.split(':');
    const addrHost = parts[0].trim();
    const port = parts.length > 1 ? parseInt(parts[1], 10) : 7777;
    if (!addrHost || !(port > 0)) { setOnlineMsg('主机地址格式应为 IP:端口。'); return; }
    stopOnlineWait();
    setOnlineMsg('正在连接主机 ' + addr + ' …');
    setTimeout(() => {
      let res = null;
      try {
        res = JSON.parse(String(host.netJoin(addrHost, port,
          selectedDeckIds ? JSON.stringify(selectedDeckIds) : '',
          ($('joinName').value || '').trim() || '手机玩家')));
      } catch (e) { res = { ok: false, error: e.message }; }
      if (!res || !res.ok) { setOnlineMsg('加入失败：' + ((res && res.error) || '未知错误')); return; }
      onlineRole = 'guest';
      $('onlineBox').hidden = true;
      setOnlineMsg('');
      toast('已加入房间 ' + (res.roomCode || '') + '（主机：' + (res.hostName || '主机') + '）');
      enterBattle(res);
    }, 40);
  }

  function cancelOnline() {
    stopOnlineWait();
    if (host) {
      try {
        if (onlineRole === 'host' && typeof host.netHostStop === 'function') host.netHostStop();
        else if (onlineRole === 'guest' && typeof host.netLeave === 'function') host.netLeave();
      } catch (_) { }
    }
    onlineRole = 'local';
    $('onlineBox').hidden = true;
    setOnlineMsg('');
  }

  // ── 状态应用与渲染 ──────────────────────────────────────────

  function applySnapshot(snap) {
    if (!snap) return;
    if (!snap.ok) {
      if (snap.error) setMsg(snap.error);
      return;
    }
    snapshot = snap;
    const view = snap.view;
    const actions = snap.actions || {};
    if (!view) { setMsg('加载对局中…'); return; }
    if (selectedHandUid && !(view.selfHand || []).some(c => c.uid === selectedHandUid)) selectedHandUid = null;
    if (selectedUnitUid && !(view.selfLine || []).some(c => c.uid === selectedUnitUid)) selectedUnitUid = null;
    renderAll(view, actions, snap);
    handleTarget(snap);
    handleResult(view);
    const hint = defaultHint(view, snap);
    setMsg(snap.connected === false ? '与主机的连接已断开。' : (snap.error || snap.rejection || hint));
  }

  function defaultHint(view, snap) {
    if (view.phase === 'over') return '对局结束。';
    if (snap.busy) return view.activePlayerSide === 'enemy' ? '对手行动中…' : '正在结算…';
    if (view.activePlayerSide === 'enemy') return '对手回合，等待对手行动…';
    if (snap.pendingTarget) return '请先完成目标选择。';
    return '轮到我方：点击手牌打出，或点击场上单位攻击 / 推进。';
  }

  function renderAll(view, actions, snap) {
    renderStatus(view, actions, snap);
    renderBoard(view, actions, snap);
    renderHand(view, actions, snap);
    renderBars(view, actions, snap);
  }

  function renderStatus(view, actions, snap) {
    $('btTurn').textContent = '第 ' + view.turn + ' 回合';
    const side = $('btSide');
    if (view.phase === 'over') {
      side.textContent = '对局结束';
      side.className = 'bt-status-side over';
    } else if (view.activePlayerSide === 'self') {
      side.textContent = '我方回合';
      side.className = 'bt-status-side';
    } else {
      side.textContent = '敌方回合';
      side.className = 'bt-status-side enemy';
    }
    $('btCredits').textContent = '指挥点 ' + view.selfKredits + '/' + view.selfMaxKredits
      + ' · 敌方 ' + (view.enemyKredits != null ? view.enemyKredits : '?') + '/' + (view.enemyMaxKredits != null ? view.enemyMaxKredits : '?')
      + ' · 牌库 ' + view.selfDeckCount + ' · 敌方手牌 ' + (view.enemyHandCount != null ? view.enemyHandCount : '?');
    $('endTurn').disabled = !(actions.canEndTurn && view.phase === 'play' && view.activePlayerSide === 'self' && !snap.busy);
    $('concede').disabled = view.phase === 'over' || !!snap.busy;
    $('handCount').textContent = '（' + ((view.selfHand || []).length) + '）';
  }

  function cardEl(card, opts) {
    opts = opts || {};
    const el = document.createElement('div');
    let cls = 'bt-card';
    if (opts.enemy) cls += ' enemy';
    if (card.isHq) cls += ' hq';
    if (opts.playable) cls += ' playable';
    if (opts.selected) cls += ' selected';
    if (opts.attackable) cls += ' attackable';
    if (card.isCounterArmed) cls += ' armed';
    el.className = cls + (opts.fog ? ' obscured' : '');
    el.title = cardName(card) + (card.definition && card.definition.text ? '：' + card.definition.text : '');

    const top = document.createElement('div');
    top.className = 'bt-card-top';
    if (!card.isHq && card.effectiveCost != null) {
      const cost = document.createElement('span');
      cost.className = 'bt-cost';
      cost.textContent = card.effectiveCost;
      top.append(cost);
    }
    const name = document.createElement('span');
    name.className = 'bt-name';
    name.textContent = cardName(card);
    top.append(name);
    el.append(top);

    const stats = document.createElement('div');
    stats.className = 'bt-stats';
    stats.textContent = cardStats(card);
    if (stats.textContent) el.append(stats);

    const kws = Array.isArray(card.keywords)
      ? card.keywords.filter(k => k && k !== 'card' && k !== 'Card' && !k.endsWith('Spent'))
      : [];
    if (kws.length) {
      const kw = document.createElement('div');
      kw.className = 'bt-text';
      const info = window.orcInsignia;
      if (info && opts.field) {
        kw.className = 'bt-insignia';
        for (const mark of info) {
          if (!kws.includes(mark.key)) continue;
          const spent = mark.spent && card.keywords.includes(mark.spent);
          if (spent && mark.key === 'blitz') continue;
          const icon = new Image();
          icon.alt = mark.title + (spent ? '（本回合已用）' : '');
          icon.title = icon.alt + ' · ' + mark.description;
          icon.src = mark.src;
          icon.draggable = false;
          if (spent) icon.className = 'spent';
          kw.append(icon);
        }
      } else {
        kw.textContent = kws.map(key => info?.find(m => m.key === key)?.title || key).slice(0, 4).join(' · ');
      }
      if (kw.hasChildNodes()) el.append(kw);
    }

    const text = card.definition && card.definition.text ? card.definition.text : '';
    if (text && !card.isHq) {
      const t = document.createElement('div');
      t.className = 'bt-text';
      t.textContent = text;
      el.append(t);
    }

    let badgeText = '';
    if (card.isCounterArmed) badgeText = '反制';
    else if (opts.attackable) badgeText = '可攻击';
    else if (card.isSuppressed) badgeText = '压制';
    if (badgeText) {
      const badge = document.createElement('span');
      badge.className = 'bt-badge';
      badge.textContent = badgeText;
      el.append(badge);
    }

    if (opts.onClick) {
      el.addEventListener('click', ev => { ev.stopPropagation(); opts.onClick(); });
    }
    if (opts.fog) { el.replaceChildren(); el.style.backgroundImage="none"; el.title="战争迷雾"; }
    return el;
  }

  function renderBoard(view, actions, snap) {
    const fog=!!actions.fogged && view.phase!=='over';
    document.querySelector('.bt-board').classList.toggle('fogged',fog);
    const enemyHqWrap = $('enemyHq');
    const selfHqWrap = $('selfHq');
    const enemyLine = $('enemyLine');
    const selfLine = $('selfLine');
    enemyHqWrap.replaceChildren();
    selfHqWrap.replaceChildren();
    enemyLine.replaceChildren();
    selfLine.replaceChildren();

    if (view.enemyHq) {
      enemyHqWrap.append(cardEl(view.enemyHq, { fog, enemy: true, onClick: () => onEnemyClick(view.enemyHq) }));
    }
    if (view.selfHq) {
      selfHqWrap.append(cardEl(view.selfHq, {}));
    }

    const previews = selectedUnitUid
      ? (actions.attackPreviews || []).filter(p => p.attackerUid === selectedUnitUid)
      : [];
    const attackable = new Set(previews.map(p => p.defenderUid));

    for (const card of view.enemyLine || []) {
      enemyLine.append(cardEl(card, {
        field: true, fog,
        enemy: true,
        attackable: attackable.has(card.uid),
        onClick: () => onEnemyClick(card),
      }));
    }
    for (const card of view.selfLine || []) {
      selfLine.append(cardEl(card, {
        field: true, fog: fog && (card.ownerSide === "enemy" || card.zone === "frontline"),
        selected: selectedUnitUid === card.uid,
        onClick: () => onUnitClick(card),
      }));
    }
    if (!(view.enemyLine || []).length) {
      const e = document.createElement('div');
      e.className = 'bt-hint';
      e.textContent = '敌方阵线无单位';
      enemyLine.append(e);
    }
    if (!(view.selfLine || []).length) {
      const e = document.createElement('div');
      e.className = 'bt-hint';
      e.textContent = '我方阵线无单位';
      selfLine.append(e);
    }
  }

  function renderHand(view, actions, snap) {
    const wrap = $('selfHand');
    wrap.replaceChildren();
    const playable = new Set(actions.playableUids || []);
    for (const card of view.selfHand || []) {
      wrap.append(cardEl(card, {
        playable: playable.has(card.uid) || !!card.isCounterArmed,
        selected: selectedHandUid === card.uid,
        onClick: () => onHandClick(card),
      }));
    }
    if (!(view.selfHand || []).length) {
      const e = document.createElement('div');
      e.className = 'bt-hint';
      e.textContent = '没有手牌';
      wrap.append(e);
    }
  }

  function renderBars(view, actions, snap) {
    const handBar = $('handBar');
    handBar.replaceChildren();
    handBar.hidden = true;
    if (selectedHandUid && view.phase === 'play') {
      const card = (view.selfHand || []).find(c => c.uid === selectedHandUid);
      if (card) {
        handBar.hidden = false;
        const title = document.createElement('div');
        title.className = 'bt-action-title';
        title.textContent = '已选手牌：' + cardName(card) + (card.isCounterArmed ? '（已武装反制）' : '');
        handBar.append(title);
        if (card.isCounterArmed) {
          const disarm = document.createElement('button');
          disarm.type = 'button';
          disarm.className = 'bt-primary';
          disarm.textContent = '取消反制并退回费用';
          disarm.onclick = () => sendCommand({ type: 'play', uid: card.uid });
          handBar.append(disarm);
        } else {
          const play = document.createElement('button');
          play.type = 'button';
          play.className = 'bt-primary';
          play.textContent = '打出';
          play.disabled = !(actions.playableUids || []).includes(card.uid);
          play.onclick = () => tryPlayCard(card);
          handBar.append(play);
        }
        const cancel = document.createElement('button');
        cancel.type = 'button';
        cancel.className = 'bt-btn';
        cancel.textContent = '取消';
        cancel.onclick = () => { selectedHandUid = null; renderFromSnapshot(); };
        handBar.append(cancel);
      }
    }

    const unitBar = $('unitBar');
    unitBar.replaceChildren();
    unitBar.hidden = true;
    if (selectedUnitUid && view.phase === 'play') {
      const unit = (view.selfLine || []).find(c => c.uid === selectedUnitUid);
      if (unit) {
        unitBar.hidden = false;
        const title = document.createElement('div');
        title.className = 'bt-action-title';
        title.textContent = '已选单位：' + cardName(unit) + '（' + cardStats(unit) + '）';
        unitBar.append(title);
        const previews = (actions.attackPreviews || []).filter(p => p.attackerUid === unit.uid);
        for (const p of previews) {
          const target = findCard(p.defenderUid);
          const btn = document.createElement('button');
          btn.type = 'button';
          btn.className = 'bt-btn';
          const cost = p.totalOpCost != null ? '，行动费 ' + p.totalOpCost : '';
          btn.textContent = obscured(target) ? '攻击雾中目标 ' + (previews.indexOf(p)+1) + cost : '攻击 ' + (target ? cardName(target) : p.defenderUid)
            + '（伤害 ' + (p.damageToDefender != null ? p.damageToDefender : '?')
            + ' / 反击 ' + (p.damageToAttacker != null ? p.damageToAttacker : '?') + cost + '）';
          btn.onclick = () => sendCommand({ type: 'attack', attackerUid: unit.uid, defenderUid: p.defenderUid });
          unitBar.append(btn);
        }
        if ((actions.moves || []).some(m => m.uid === unit.uid)) {
          const move = document.createElement('button');
          move.type = 'button';
          move.className = 'bt-btn';
          move.textContent = '推进到前线';
          move.onclick = () => sendCommand({ type: 'move', uid: unit.uid, toZone: 'frontline' });
          unitBar.append(move);
        }
        if (!previews.length && !(actions.moves || []).some(m => m.uid === unit.uid)) {
          const none = document.createElement('span');
          none.className = 'bt-hint';
          none.textContent = '本回合无法行动（刚部署、已行动或指挥点不足）。';
          unitBar.append(none);
        }
        const cancel = document.createElement('button');
        cancel.type = 'button';
        cancel.className = 'bt-btn';
        cancel.textContent = '取消';
        cancel.onclick = () => { selectedUnitUid = null; renderFromSnapshot(); };
        unitBar.append(cancel);
      }
    }
  }

  function renderFromSnapshot() {
    if (!snapshot || !snapshot.ok || !snapshot.view) return;
    renderAll(snapshot.view, snapshot.actions || {}, snapshot);
  }

  function findCard(uid) {
    const view = snapshot && snapshot.view;
    if (!view) return null;
    const all = [...(view.selfHand || []), ...(view.selfLine || []), ...(view.enemyLine || [])];
    if (view.selfHq) all.push(view.selfHq);
    if (view.enemyHq) all.push(view.enemyHq);
    return all.find(c => c.uid === uid) || null;
  }

  // ── 玩家操作 ──────────────────────────────────────────────

  function onHandClick(card) {
    if (!snapshot || snapshot.busy) { setMsg('请等待当前动作完成…'); return; }
    const view = snapshot.view;
    const actions = snapshot.actions || {};
    if (view.phase !== 'play' || view.activePlayerSide !== 'self') { setMsg('现在不是我方回合。'); return; }
    if (selectedHandUid === card.uid) { selectedHandUid = null; renderFromSnapshot(); return; }
    const playable = (actions.playableUids || []).includes(card.uid) || !!card.isCounterArmed;
    if (!playable) { setMsg('当前无法打出这张牌（指挥点不足或支援阵线已满）。'); return; }
    selectedHandUid = card.uid;
    selectedUnitUid = null;
    renderFromSnapshot();
  }

  function tryPlayCard(card) {
    const actions = (snapshot && snapshot.actions) || {};
    const order = (actions.orderTargets || []).find(o => o.uid === card.uid);
    if (order && Array.isArray(order.targetUids) && order.targetUids.length > 0) {
      openOrderTarget(card, order.targetUids);
      return;
    }
    sendCommand({ type: 'play', uid: card.uid });
  }

  function onUnitClick(card) {
    if (!snapshot || snapshot.busy) return;
    const view = snapshot.view;
    if (view.phase !== 'play' || view.activePlayerSide !== 'self') { setMsg('现在不是我方回合。'); return; }
    selectedUnitUid = selectedUnitUid === card.uid ? null : card.uid;
    selectedHandUid = null;
    renderFromSnapshot();
  }

  function onEnemyClick(card) {
    if (!snapshot || snapshot.busy) return;
    const view = snapshot.view;
    const actions = snapshot.actions || {};
    if (view.phase !== 'play' || view.activePlayerSide !== 'self') { setMsg('现在不是我方回合。'); return; }
    if (!selectedUnitUid) {
      setMsg('敌方 ' + cardName(card) + '（' + cardStats(card) + '）。先点选我方单位再选择攻击目标。');
      return;
    }
    const preview = (actions.attackPreviews || []).find(p => p.attackerUid === selectedUnitUid && p.defenderUid === card.uid);
    if (!preview) {
      const reason = actions.attackBlocks && actions.attackBlocks[selectedUnitUid]
        ? actions.attackBlocks[selectedUnitUid][card.uid] : '';
      setMsg(reason ? ('无法攻击：' + reason) : '无法攻击该目标（不在攻击范围内或指挥点不足）。');
      return;
    }
    sendCommand({ type: 'attack', attackerUid: selectedUnitUid, defenderUid: card.uid });
  }

  // ── 目标选择覆盖层 ──────────────────────────────────────────

  function closeTargetOverlay() {
    $('targetOverlay').hidden = true;
    $('targetChoices').replaceChildren();
    overlayMode = null;
    shownTargetKey = '';
  }

  function choiceButton(id, label, sub, selected) {
    const btn = document.createElement('button');
    btn.type = 'button';
    btn.className = 'bt-choice' + (selected ? ' selected' : '');
    const span = document.createElement('span');
    span.textContent = label;
    btn.append(span);
    if (sub) {
      const small = document.createElement('small');
      small.textContent = sub;
      btn.append(small);
    }
    return btn;
  }

  function openOrderTarget(card, targetUids) {
    overlayMode = 'order';
    shownTargetKey = '';
    $('targetTitle').textContent = '选择「' + cardName(card) + '」的目标';
    $('targetPrompt').textContent = '请选择一个合法目标。';
    $('targetConfirm').hidden = true;
    const wrap = $('targetChoices');
    wrap.replaceChildren();
    for (const uid of targetUids) {
      const target = findCard(uid);
      const label = target ? cardName(target) + '（' + cardStats(target) + '）' : uid;
      const btn = choiceButton(uid, label, target && target.zone ? target.zone : '', false);
      btn.onclick = () => {
        closeTargetOverlay();
        sendCommand({ type: 'play', uid: card.uid, targetUid: uid });
      };
      wrap.append(btn);
    }
    $('targetOverlay').hidden = false;
  }

  function handleTarget(snap) {
    const req = snap.pendingTarget;
    if (req) {
      const slot = Array.isArray(req.slots) && req.slots.length ? req.slots[0] : null;
      const allowed = slot && Array.isArray(slot.allowed) ? slot.allowed : [];
      const key = String(req.requestId || '') + '|' + allowed.map(a => a.id).join(',');
      if (overlayMode === 'host' && shownTargetKey === key) return;
      overlayMode = 'host';
      shownTargetKey = key;
      openHostTarget(req, slot, allowed);
      return;
    }
    if (overlayMode === 'host') closeTargetOverlay();
  }

  function openHostTarget(req, slot, allowed) {
    const min = slot && slot.min ? slot.min : 1;
    const max = slot && slot.max ? slot.max : 1;
    $('targetTitle').textContent = req.prompt ? '请选择' : '请选择目标';
    const promptParts = [];
    if (req.prompt) promptParts.push(req.prompt);
    if (req.sourceCard) promptParts.push('来源：' + cardName(req.sourceCard));
    if (max > 1) promptParts.push('需要选择 ' + min + '～' + max + ' 项。');
    $('targetPrompt').textContent = promptParts.join(' · ');
    const wrap = $('targetChoices');
    wrap.replaceChildren();
    const chosen = new Set();

    if (max <= 1) {
      $('targetConfirm').hidden = true;
      for (const choice of allowed) {
        const card = choice.card || null;
        const label = card ? cardName(card) + '（' + cardStats(card) + '）' : (choice.label || choice.id);
        const btn = choiceButton(choice.id, label, card ? (card.zone || '') : '', false);
        btn.onclick = () => answerHostTarget([choice.id]);
        wrap.append(btn);
      }
      if (!allowed.length) {
        const empty = document.createElement('div');
        empty.className = 'bt-hint';
        empty.textContent = '没有可选目标，请取消。';
        wrap.append(empty);
      }
    } else {
      $('targetConfirm').hidden = false;
      const confirm = $('targetConfirm');
      const sync = () => {
        confirm.disabled = chosen.size < min || chosen.size > max;
        confirm.textContent = '确认（已选 ' + chosen.size + '）';
      };
      for (const choice of allowed) {
        const card = choice.card || null;
        const label = card ? cardName(card) + '（' + cardStats(card) + '）' : (choice.label || choice.id);
        const btn = choiceButton(choice.id, label, card ? (card.zone || '') : '', false);
        btn.onclick = () => {
          if (chosen.has(choice.id)) { chosen.delete(choice.id); btn.classList.remove('selected'); }
          else if (chosen.size < max) { chosen.add(choice.id); btn.classList.add('selected'); }
          sync();
        };
        wrap.append(btn);
      }
      confirm.onclick = () => answerHostTarget(Array.from(chosen));
      sync();
    }
    $('targetOverlay').hidden = false;
  }

  function answerHostTarget(ids) {
    closeTargetOverlay();
    if (!host) return;
    const isGuest = onlineRole === 'guest';
    const fn = isGuest ? 'netAnswerChoice' : 'matchAnswerChoice';
    if (typeof host[fn] !== 'function') return;
    let res = null;
    try { res = JSON.parse(String(host[fn](JSON.stringify(ids)))); }
    catch (e) { setMsg('提交选择失败：' + e.message); return; }
    applySnapshot(res);
  }

  function cancelTarget() {
    if (overlayMode === 'host' && host) {
      const isGuest = onlineRole === 'guest';
      const fn = isGuest ? 'netCancelChoice' : 'matchCancelChoice';
      if (typeof host[fn] === 'function') {
        closeTargetOverlay();
        let res = null;
        try { res = JSON.parse(String(host[fn]())); } catch (_) { return; }
        applySnapshot(res);
        return;
      }
    }
    closeTargetOverlay();
  }

  // ── 结算 ──────────────────────────────────────────────────

  function handleResult(view) {
    if (view.phase === 'over') {
      if (resultShown) return;
      resultShown = true;
      $('resultTitle').textContent = view.resultTitle || '对局结束';
      const reason = view.resultReason === 'mutual-surrender' ? '（双方投降）' : view.resultReason === 'concede' ? '（认输）' : '';
      $('resultDetail').textContent = '第 ' + (view.finalTurn != null ? view.finalTurn : view.turn) + ' 回合 · 我方总部 '
        + (view.selfHq && view.selfHq.health != null ? view.selfHq.health : 0) + ' / 敌方总部 '
        + (view.enemyHq && view.enemyHq.health != null ? view.enemyHq.health : 0) + reason;
      closeTargetOverlay();
      $('againBtn').hidden = onlineRole !== 'local';
      $('resultOverlay').hidden = false;
    } else if (resultShown) {
      resultShown = false;
      $('resultOverlay').hidden = true;
    }
  }

  // ── 绑定 ──────────────────────────────────────────────────

  function bind() {
    host = nativeHost();
    $('quickStart').onclick = () => startMatch(null, null);
    $('refreshDecks').onclick = () => { loadDecks(); toast('已刷新牌组'); };
    $('btMenu').onclick = leaveBattle;
    $('endTurn').onclick = () => sendCommand({ type: 'end' });
    $('concede').onclick = () => {
      if (confirm('确认认输并结束本局？')) sendCommand({ type: 'concede' });
    };
    $('targetCancel').onclick = cancelTarget;
    $('againBtn').onclick = () => {
      $('resultOverlay').hidden = true;
      startMatch(lastPlayerDeck, lastOpponentDeck);
    };
    $('backBtn').onclick = leaveBattle;
    if ($('hostStart')) $('hostStart').onclick = startHost;
    if ($('joinStart')) $('joinStart').onclick = startJoin;
    if ($('onlineStop')) $('onlineStop').onclick = cancelOnline;
    loadDecks();
  }

  window.orcLeaveDeck = function () {
    if (overlayMode) { cancelTarget(); return false; }
    if (battleActive) { leaveBattle(); return false; }
    if (onlineRole !== 'local') { cancelOnline(); return false; }
    location.href = 'OrC-Mobile.html';
    return false;
  };

  bind();
})();
