(() => {
  'use strict';

  const $ = id => document.getElementById(id);
  const searchInput = $('search');
  const clearBtn = $('clearSearch');
  const typeTabs = $('typeTabs');
  const factionFilter = $('factionFilter');
  const sortSelect = $('sortSelect');
  const gridWrap = $('gridWrap');
  const gridInner = $('grid');
  const emptyEl = $('empty');
  const countsEl = $('counts');
  const detailEl = $('detail');
  const deckListEl = $('deckList');
  const deckCountEl = $('deckCount');
  const deckNameInput = $('deckName');
  const saveDeckBtn = $('saveDeck');
  const savedDecksEl = $('savedDecks');
  const toastEl = $('toast');

  let allCards = [];
  let cardMap = new Map();
  let filtered = [];
  let typeFilter = 'all';
  let factionValue = '';
  let sortMode = 'default';
  let query = '';
  let composing = false;
  let selectedId = null;
  let deck = [];
  let savedDecks = [];
  let deckTarget = 'player'; // 'player' = 我方牌组；'ai' = AI 对手牌组
  let aiDecks = [];
  let aiActive = '';
  let cols = 1, cardW = 132, cardH = 188, gap = 12, rowH = 200, padX = 12, padY = 10;
  let lastRenderMs = 0;
  let lastIndex = -1;
  let lastStart = -1;
  let lastEnd = -1;
  let lastLayoutKey = '';
  let sampling = false;
  let toastTimer = 0;
  let searchTimer = 0;
  const renderedEls = new Map();
  const cardPool = [];
  const imageCache = new Map();
  const ownedCounts = new Map();
  const IMAGE_CACHE_LIMIT = 180;

  const typeLabel = { unit: '单位', order: '指令', counter: '反制' };
  const esc = s => String(s ?? '').replace(/[&<>"']/g, c => (
    { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]
  ));

  function toast(msg, isErr) {
    toastEl.textContent = msg;
    toastEl.className = 'toast' + (isErr ? ' err' : '');
    toastEl.hidden = false;
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => { toastEl.hidden = true; }, 2200);
  }

  const mobile=Boolean(window.orcSnapshot || window.OrcHost);
  const aiSupported=!mobile && typeof collectionStore.aiDecks === 'function';
  const landscape=matchMedia('(orientation:landscape)');
  const panel=$('app');
  panel.classList.toggle('androidHost',Boolean(window.OrcHost));
  function toggle(mode){
    panel.dataset.panel=panel.dataset.panel===mode?'':mode;
  }
  const top=panel.querySelector('.topbar');
  top.append(panel.querySelector('.searchbox'),$('costs'));
  for(const [id,text] of [['filterMenu','筛选'],['manage','牌组']]){
    const b=document.createElement('button');b.id=id;b.textContent=text;b.onclick=()=>toggle(id);top.append(b);
  }
  const deckPanel=panel.querySelector('.deck-panel');
  const footer=document.createElement('div');footer.className='deckFoot';
  footer.append(deckCountEl,saveDeckBtn,$('sortie'));deckPanel.append(footer);
  $('sortie').textContent='出战';
  const deckTitle=document.createElement('button');deckTitle.id='deckTitle';deckTitle.onclick=()=>toggle('manage');
  deckPanel.prepend(deckTitle);
  const curve=document.createElement('div');
  curve.className='costCurve';
  deckTitle.after(curve);
  for(let i=0;i<10;i++){
    const bar=document.createElement('button');
    bar.type='button';bar.textContent=i===9?'9+':i;
    bar.onclick=()=>$('fee'+i).click();
    curve.append(bar);
  }
  const hint=mobile?'拖至右侧加入 · 轻点预览':'单击或拖入加牌 · 右键减牌';
  panel.querySelector('.hint').textContent=hint;
  const guide=document.createElement('div');guide.className='deckGuide';guide.textContent=hint;
  deckPanel.insertBefore(guide,footer);
  const targetBtn=document.createElement('button');
  targetBtn.id='deckTarget';targetBtn.type='button';
  targetBtn.onclick=()=>setDeckTarget(deckTarget==='ai'?'player':'ai');
  if(aiSupported)deckPanel.insertBefore(targetBtn,deckPanel.querySelector('.deck-actions'));
  const refreshTitle=()=>deckTitle.textContent=deckNameInput.value||'新建牌组';
  deckNameInput.addEventListener('input',refreshTitle);
  function computeLayout() {
    if(landscape.matches){
      document.body.dataset.layout='wide';
      cols=4;
      const width=gridWrap.clientWidth||innerWidth*.78;
      // Reserve space under both rows for the copy counters on wide phones.
      padY=Math.round(innerHeight*.032);
      const space=Math.max(20,Math.round(innerHeight*.068));
      const usableHeight=gridWrap.clientHeight || innerHeight*.91;
      const heightLimit=Math.floor((usableHeight-padY*2-space*2)/2/1.402);
      cardW=Math.min(Math.floor(width*.18),Math.max(86,heightLimit));
      cardH=Math.round(cardW*1.402);
      gap=Math.round((width-4*cardW)/5);
      padX=gap;
      rowH=cardH+space;return;
    }
    const compact = window.innerWidth <= 760;
    document.body.dataset.layout = compact ? 'compact' : 'wide';
    gap = compact ? 8 : 12;
    padX = compact ? 8 : 12;
    padY = compact ? 6 : 10;
    const avail = Math.max(80, gridWrap.clientWidth - padX * 2);
    const targetW = compact ? 108 : 184;
    cols = Math.max(1, Math.floor((avail + gap) / (targetW + gap)));
    cardW = Math.max(64, Math.floor((avail - gap * (cols - 1)) / cols));
    cardH = Math.round(cardW * 1.402);
    rowH = cardH + gap;
  }

  function updateCounts(rendered, total, renderMs) {
    countsEl.textContent = `${total} 张`;
  }

  const labels={infantry:'步兵',tank:'坦克',artillery:'炮兵',fighter:'战斗机',bomber:'轰炸机',
    Standard:'普通',Limited:'限定',Special:'特殊',Elite:'精英',ambush:'伏击',blitz:'闪击',
    fury:'狂怒',smokescreen:'烟幕',guard:'守护',heavyArmor1:'重甲 1',heavyArmor2:'重甲 2',
    heavyArmor3:'重甲 3',mobilize:'动员',alpine:'山地',pincer:'钳击',covert:'隐蔽',intel:'情报',intel1:'情报 1',intel2:'情报 2',intel3:'情报 3',salvage:'回收',shock:'冲击'};
  const label=k=>Object.hasOwn(labels,k)?labels[k]:k;
  const rules=c=>[...(c.traits||[]).map(label),c.text].filter(Boolean).join(' · ');
  const costs=new Set();
  const magnifier=$('magnifier');
  function setupFilters(){
    for(let n=0;n<=9;n++){
      const b=document.createElement('button');
      b.textContent=n===9?'9+':n;b.id='fee'+n;
      b.onclick=()=>{
        if(costs.has(n))costs.delete(n);else costs.add(n);
        b.classList.toggle('active',costs.has(n));applyFilter();
      };
      $('costs').append(b);
    }
    function options(id,title,values){
      const select=$(id);
      select.add(new Option(title,''));
      for(const v of [...new Set(values.filter(Boolean))].sort())select.add(new Option(label(v),v));
      select.onchange=()=>applyFilter();
    }
    options('branch','兵种',allCards.filter(c=>c.type==='unit').map(c=>c.unit));
    options('rarity','稀有度',allCards.map(c=>c.rarity));
    options('trait','关键词',allCards.flatMap(c=>c.traits||[]));
    $('resetFilters').onclick=()=>{
      for(const id of ['trait','rarity','branch','factionFilter','search'])$(id).value='';
      query=factionValue='';costs.clear();sortSelect.value=sortMode='default';
      $('costs').querySelectorAll('button').forEach(b=>b.classList.remove('active'));
      typeTabs.querySelector('[data-type=all]').click();applyFilter();
    };
  }

  function applyFilter(resetScroll = true) {
    magnifier.hidden=true;
    const q = query.trim().toLowerCase();
    const branchValue = $('branch').value;
    const traitValue = $('trait').value;
    const rarityValue = $('rarity').value;
    let list = allCards.filter(c => {
      if (typeFilter !== 'all' && c.type !== typeFilter) return false;
      if (factionValue && c.faction !== factionValue) return false;
      if(costs.size&&!costs.has(Math.min(9,c.cost)))return false;
      if(branchValue && branchValue!==c.unit)return false;
      if(traitValue && !c.traits?.includes(traitValue))return false;
      if(rarityValue && rarityValue!==c.rarity)return false;
      if (q.length && !(c._search || (c._search = `${c.name} ${rules(c)} ${c.id}`.toLowerCase())).includes(q)) return false;
      return true;
    });
    if (sortMode === 'cost') {
      list = list.slice().sort((a, b) => a.cost - b.cost || a.name.localeCompare(b.name, 'zh-Hans-CN'));
    } else if (sortMode === 'name') {
      list = list.slice().sort((a, b) => a.name.localeCompare(b.name, 'zh-Hans-CN'));
    } else if (sortMode === 'attack') {
      list = list.slice().sort((a, b) => (b.attack ?? -1) - (a.attack ?? -1) || a.cost - b.cost);
    }
    filtered = list;
    if (resetScroll) { gridWrap.scrollTop = 0; }
    if (!selectedId || !filtered.some(c => c.id === selectedId)) {
      selectedId = filtered.length ? filtered[0].id : null;
    }
    emptyEl.hidden = filtered.length > 0;
    renderVisible(true);
    renderDetail();
  }

  function artImage(id) {
    let img = imageCache.get(id);
    if (img) {
      imageCache.delete(id);
      imageCache.set(id, img);
      return img;
    }
    img = document.createElement('img');
    img.draggable = false;
    img.alt = '';
    img.draggable=false;
    img.decoding = 'async';
    img.loading = 'lazy';
    img.src = collectionStore.art(id);
    imageCache.set(id, img);
    if (imageCache.size > IMAGE_CACHE_LIMIT) {
      imageCache.delete(imageCache.keys().next().value);
    }
    return img;
  }

  function acquireCardEl() {
    const el = cardPool.pop();
    if (el) { return el; }
    const created = document.createElement('article');
    created.className = 'card';
    return created;
  }

  function releaseCardEl(el) {
    el.onpointerenter = el.onpointerleave = null;
    el.oncontextmenu = el.ondragstart = el.ondragend = null;
    el.remove();
    if (cardPool.length < 160) { cardPool.push(el); }
  }

  let faces={}, revision=0;
  const customFace=id=>'/api/face/'+encodeURIComponent(id)+'?v='+revision;
  window.refreshFaces=async()=>{
    if(mobile || !window.chrome?.webview)return;
    const r=await fetch('/api/face-choices',{cache:'no-store'});
    if(!r.ok)return;
    const old=faces;faces=await r.json();revision++;
    for(const [id,el] of renderedEls)if(old[id]||faces[id])fillCardEl(el,cardMap.get(id));
    magnifier.hidden=true;
    renderDeck();
  };
  window.addEventListener('focus',()=>{if(window.__orcReady)window.refreshFaces().catch(console.error);});
  // Use the visible ink bounds, not the font line box. SVG keeps the same
  // coordinates in the grid and in the cloned, enlarged preview.
  const metricPen=document.createElement('canvas').getContext('2d');
  const inkCache=new Map();
  function centerInk(face) {
    for(const label of face.querySelectorAll('strong,b')) {
      const title=label.tagName==='STRONG', text=label.textContent;
      if(!text)continue;
      const font=title?'700 100px OrcSans':'900 100px OrcDigits';
      const key=font+text;
      if(!inkCache.has(key)){
        metricPen.font=font;
        inkCache.set(key,metricPen.measureText(text));
      }
      const m=inkCache.get(key), x=-m.actualBoundingBoxLeft,y=-m.actualBoundingBoxAscent;
      const w=m.actualBoundingBoxRight-x,h=m.actualBoundingBoxDescent-y;
      if(w<=0||h<=0)continue;
      const em=title?(face.classList.contains('unit')?33:41):0;
      const height=title?Math.max(h,100*(em===33?75:55)/em):h;
      label.innerHTML=`<svg viewBox="${x} ${y+(h-height)/2} ${w} ${height}" width="100%" height="100%"><text style="font:${font}" fill="currentColor">${esc(text)}</text></svg>`;
    }
  }
  Promise.allSettled(['700 100px OrcSans','900 100px OrcDigits'].map(f=>document.fonts.load(f))).then(()=>{
    inkCache.clear();
    document.querySelectorAll('.face:not(.customFace)').forEach(centerInk);
  });
  function fillCardEl(el, c) {
    const unit=c.type==='unit';
    const body=rules(c);
    const traits=(c.traits||[]).map(label).join(' · ');
    el.dataset.id = c.id;
    el.dataset.type = c.type;
    el.draggable=!mobile;
    const artMarkup = c.art ? '<div class="illustration"></div>' : `<div class="illustration">${esc(label(c.unit)||typeLabel[c.type])}</div>`;
    el.innerHTML=`<div class="face ${unit?'unit':c.type==='counter'?'counter':'order'}">
      ${artMarkup}
      <i class="frame"></i><b class="price ${String(c.cost).length>1?'multiple':''}">${c.cost}</b>
      <strong style="font-size:${Math.min(unit?6.6:8.8,(unit?73:88)/Math.max(1,c.name.length))}cqw">${esc(c.name)}</strong>
      ${unit?`<i class="emblem" data-unit="${esc(c.unit)}"></i><b class="k">K</b><b class="op">${c.op??'–'}</b>
      <b class="atk ${c.attack>=10?'multipleStat':''}">${c.attack??'–'}</b><b class="hp ${c.defense>=10?'multipleStat':''}">${c.defense??'–'}</b>`:''}
      ${traits?`<span class="keywords" style="font-size:${Math.min(5.8,88/traits.length)}cqw">${esc(traits)}</span>`:''}
      <div class="rules" style="font-size:${body.length>100?3.1:body.length>72?3.6:body.length>54?4.1:4.8}cqw">${esc(c.text||'')}</div></div>`;
    if(!faces[c.id])centerInk(el.firstElementChild);
    el.classList.toggle('alternate',!!faces[c.id]);
    if(faces[c.id]){
      const image=new Image();image.alt=c.name;image.src=customFace(c.id);
      image.className='face customFace';image.draggable=false;el.replaceChildren(image);
    }else if (c.art) {
      const holder = el.querySelector('.illustration');
      if (holder) { holder.replaceChildren(artImage(c.id)); }
    }
    if(!mobile&&window.chrome?.webview){
      const edit=document.createElement('button');
      edit.className='faceEdit';edit.textContent=faces[c.id]?'异画':'卡面';
      edit.title='编辑卡面与异画';edit.type='button';edit.draggable=false;
      edit.onpointerdown=e=>e.stopPropagation();
      edit.onclick=e=>{e.preventDefault();e.stopPropagation();magnifier.hidden=true;window.chrome.webview.postMessage('edit-face:'+c.id);};
      el.append(edit);
      const studio=document.createElement('button');
      studio.className='faceEdit studioEdit';studio.textContent='Studio';
      studio.title='在 DIY 工坊 Studio 中打开这张卡';studio.type='button';studio.draggable=false;
      studio.onpointerdown=e=>e.stopPropagation();
      studio.onclick=e=>{e.preventDefault();e.stopPropagation();magnifier.hidden=true;window.chrome.webview.postMessage('studio-card:'+c.id);};
      el.append(studio);
    }
    function preview(){
      const r=el.getBoundingClientRect();
      magnifier.replaceChildren(el.firstElementChild.cloneNode(true));
      const caption=document.createElement('p');caption.textContent=body;
      if(body.length>48)magnifier.append(caption);
      magnifier.hidden=false;
      const w=magnifier.offsetWidth;
      magnifier.style.left=Math.max(4,r.right+w+16<innerWidth?r.right+10:r.left-w-10)+'px';
      magnifier.style.top=Math.max(4,Math.min(innerHeight-magnifier.offsetHeight-6,r.top-60))+'px';
    };
    el.onpointerenter=e=>{
      if(!mobile && e.pointerType==='mouse' && !e.buttons && !document.body.classList.contains('dragging')) preview();
    };
    el.onclick=e=>{
      if(suppressTap || e.button!==0 || gesture || e.defaultPrevented)return;
      selectCard(c.id);
      if(mobile || e.pointerType==='touch' || e.sourceCapabilities?.firesTouchEvents)preview();
      else addToDeck(c.id);
    };
    el.onpointerleave=()=>magnifier.hidden=true;
    el.oncontextmenu=e=>{e.preventDefault();if(!mobile && !gesture && !e.sourceCapabilities?.firesTouchEvents)removeFromDeck(c.id);};
    el.ondragstart=e=>{
      if(gesture){e.preventDefault();return;}
      magnifier.hidden=true;
      e.dataTransfer.setData('application/x-orc-card',c.id);
      e.dataTransfer.effectAllowed='copy';document.body.classList.add('dragging');
    };
    el.ondragend=()=>document.body.classList.remove('dragging');
  }

  function renderVisible(force = false) {
    const t0 = performance.now();
    computeLayout();
    const total = filtered.length;
    if (!total) {
      for (const el of renderedEls.values()) { releaseCardEl(el); }
      renderedEls.clear();
      gridInner.style.height = '0px';
      lastIndex = -1; lastStart = lastEnd = -1; lastLayoutKey = '';
      lastRenderMs = performance.now() - t0;
      updateCounts(0, 0, lastRenderMs);
      return;
    }
    const rows = Math.ceil(total / cols);
    const layoutKey = `${cols}|${cardW}|${cardH}|${gap}|${rowH}|${padX}|${padY}|${total}`;
    const scrollTop = gridWrap.scrollTop;
    const viewH = gridWrap.clientHeight || 600;
    const firstRow = Math.max(0, Math.floor((scrollTop - padY) / rowH) - 1);
    const lastRow = Math.min(rows - 1, Math.floor((scrollTop - padY + viewH) / rowH) + 1);
    const start = firstRow * cols;
    const end = Math.min(total, (lastRow + 1) * cols);
    if (!force && start === lastStart && end === lastEnd && layoutKey === lastLayoutKey) {
      lastRenderMs = performance.now() - t0;
      return;
    }
    gridInner.style.height = `${rows * rowH + padY * 2}px`;
    const keep = new Set();
    for (let i = start; i < end; i++) {
      const c = filtered[i];
      keep.add(c.id);
      let el = renderedEls.get(c.id);
      if (!el) {
        el = acquireCardEl();
        fillCardEl(el, c);
        gridInner.appendChild(el);
        renderedEls.set(c.id, el);
      }
      el.dataset.owned=String(ownedCounts.get(c.id) || 0);
      el.dataset.index = String(i);
      el.style.left = `${padX + (i % cols) * (cardW + gap)}px`;
      el.style.top = `${padY + Math.floor(i / cols) * rowH}px`;
      el.style.width = `${cardW}px`;
      el.style.height = `${cardH}px`;
      el.classList.toggle('selected', c.id === selectedId);
    }
    for (const [id, el] of renderedEls) {
      if (!keep.has(id)) { releaseCardEl(el); renderedEls.delete(id); }
    }
    lastIndex = end - 1;
    lastStart = start; lastEnd = end; lastLayoutKey = layoutKey;
    lastRenderMs = performance.now() - t0;
    updateCounts(end - start, total, lastRenderMs);
  }

  function selectCard(id) {
    if(selectedId===id)return;
    selectedId = id;
    for (const [cid, el] of renderedEls) {
      el.classList.toggle('selected', cid === id);
    }
    renderDetail();
  }

  function renderDetail() {
    const c = selectedId ? cardMap.get(selectedId) : null;
    if (!c) {
      detailEl.innerHTML = '<div class="placeholder">选择一张卡牌查看详情</div>';
      return;
    }
    const stats=c.type==='unit'?` · 攻防 ${c.attack}/${c.defense} · 行动 ${c.op??'–'}`:'';
    detailEl.innerHTML = `
      <div class="detail-card">
        <div class="detail-info">
          <h3 class="detail-name">${esc(c.name)}</h3>
          <div class="detail-meta">
            <span class="badge gold">${esc(typeLabel[c.type] || c.type)}</span>
            ${c.faction ? `<span class="badge">${esc(c.faction)}</span>` : ''}
            ${c.origin ? `<span class="badge">${esc(c.origin)}</span>` : ''}
            ${c.set ? `<span class="badge">${esc(c.set)}</span>` : ''}
          </div>
          <div>费用 ${c.cost}${stats}</div>
        </div>
      </div>
      <div class="detail-text">${esc(rules(c) || '无额外效果')}</div>
      <div class="detail-actions">
        <button id="addToDeck" class="btn-primary" type="button">加入牌组 +</button>
        <button id="removeFromDeck" class="btn-ghost" type="button">移除一张</button>
        ${(!mobile&&window.chrome?.webview)?'<button id="editStudio" class="btn-ghost" type="button">在 Studio 编辑</button>':''}
      </div>`;
    if(mobile)$('addToDeck').remove();
    else $('addToDeck').addEventListener('click', () => addToDeck(c.id));
    $('removeFromDeck').addEventListener('click', () => removeFromDeck(c.id));
    $('editStudio')?.addEventListener('click', () => window.chrome.webview.postMessage('studio-card:'+c.id));
  }

  const target=document.querySelector('.side');
  const switchPanel=$('switchPanel');
  switchPanel.onclick=()=>{
    const expanded=target.classList.toggle('expanded');
    switchPanel.textContent=expanded?'返回卡池':'管理牌组';
    gridWrap.hidden=expanded;
    if(!expanded)window.dispatchEvent(new Event('resize'));
  };
  window.matchMedia('(max-width:760px)').addEventListener('change',()=>{
    if(target.classList.contains('expanded'))switchPanel.click();
  });
  target.ondragover=e=>{
    if(e.dataTransfer.types.includes('application/x-orc-card')){
      e.preventDefault();e.dataTransfer.dropEffect='copy';
    }
  };
  target.ondrop=e=>{
    e.preventDefault();document.body.classList.remove('dragging');
    const id=e.dataTransfer.getData('application/x-orc-card');
    if(cardMap.has(id)){selectCard(id);addToDeck(id);}
  };
  let baseline='[]';
  const dirty=()=>JSON.stringify(deck)!==baseline;
  window.orcLeaveDeck=()=>!dirty()||confirm('修改尚未保存。作战室只能使用已保存的牌组，仍然离开？');
  function loadDeck(d){
    if(dirty()&&!confirm('放弃尚未保存的牌组修改？'))return false;
    deck=d?d.cardIds.slice():[];
    deckNameInput.value=d?.name||'';
    baseline=JSON.stringify(deck);
    if(deckTarget==='player')window.dispatchEvent(new CustomEvent('orcSaved',{detail:d}));
    renderDeck();return true;
  }
  window.orcLoadDeck=loadDeck;
  $('newDeck').onclick=()=>{if(loadDeck(null))deckNameInput.focus();};
  $('copyDeck').onclick=()=>{
    if(!deck.length)return toast('请先加入卡牌',true);
    deckNameInput.value=deckNameInput.value.slice(0,26)+' 副本';
    baseline='[]';deckNameInput.select();
  };
  deckListEl.oncontextmenu=e=>{
    const row=e.target.closest('.deck-row');
    if(row){e.preventDefault();removeFromDeck(row.dataset.id);}
  };
  gridWrap.addEventListener('scroll',()=>magnifier.hidden=true);
  function addToDeck(id) {
    const c = cardMap.get(id);
    if (!c) { return; }
    deck.push(id);
    renderDeck();
    const row=deckListEl.querySelector('.deck-row[data-id="'+CSS.escape(id)+'"]');
    row?.scrollIntoView({block:'nearest'});
    row?.animate([{filter:'brightness(1.8)'},{filter:'brightness(1)'}],{duration:240});
  }

  function removeFromDeck(id) {
    const idx = deck.lastIndexOf(id);
    if (idx >= 0) {
      deck.splice(idx, 1);
      renderDeck();
    }
  }

  function renderDeck() {
    refreshTitle();
    ownedCounts.clear();
    for (const id of deck) { ownedCounts.set(id, (ownedCounts.get(id) || 0) + 1); }
    for(const [id,el] of renderedEls)el.dataset.owned=String(ownedCounts.get(id) || 0);
    deckCountEl.textContent = `${deck.length} 张`;
    const bins=Array(10).fill(0);
    for(const id of deck)bins[Math.max(0,Math.min(9,cardMap.get(id)?.cost??0))]++;
    const peak=Math.max(1,...bins);
    bins.forEach((n,i)=>{
      const b=curve.children[i];
      b.style.setProperty('--amount',(n/peak*92)+'%');
      b.title=b.textContent+' K · '+n+' 张';
    });
    if (!deck.length) {
      deckListEl.innerHTML = '<div class="deck-empty">从左侧挑选卡牌</div>';
      return;
    }
    const existing=new Map([...deckListEl.querySelectorAll('.deck-row')].map(row=>[row.dataset.id,row]));
    deckListEl.querySelector('.deck-empty')?.remove();
    let index=0;
    for (const [id, n] of [...ownedCounts].sort(([a],[b])=>(cardMap.get(a)?.cost??0)-(cardMap.get(b)?.cost??0))) {
      const c = cardMap.get(id);
      let row=existing.get(id);
      if(!row){
        row=document.createElement('div');
        row.className='deck-row';row.dataset.id=id;
        row.innerHTML=`
          <b>${c?.cost??"?"}</b><span class="d-name">${esc(c ? c.name : id)}</span>
          ${(c?.art||faces[id])?`<img src="${esc(faces[id]?customFace(id):collectionStore.art(id))}" alt="">`:''}<span class="d-count">×${n}</span>
          <button type="button" title="移除一张" aria-label="移除一张">−</button>
        `;
      }else{
        existing.delete(id);
        row.querySelector('.d-count').textContent='×'+n;
      }
      const next=deckListEl.children[index++];
      if(row!==next)deckListEl.insertBefore(row,next||null);
    }
    for(const row of existing.values())row.remove();
  }
  deckListEl.onclick=e=>{
    const row=e.target.closest('.deck-row');
    if(row)removeFromDeck(row.dataset.id);
  };

  function renderSavedDecks() {
    const ai = deckTarget === 'ai';
    const list = ai ? aiDecks : savedDecks;
    if (!list.length) {
      savedDecksEl.innerHTML = `<div class="deck-empty">${ai ? '暂无 AI 对手卡组' : '暂无已保存牌组'}</div>`;
      return;
    }
    savedDecksEl.innerHTML = list.map((d, i) => `
      <div class="saved-deck${ai && aiActive === d.filePath ? ' active' : ''}" data-name="${esc(d.name)}" data-index="${i}">
        <span class="s-name">${esc(d.name)}</span>
        <span class="s-count">${(d.cardIds || []).length} 张</span>
        <button type="button" class="deck-load">载入</button>
        ${ai ? `<button type="button" class="deck-active">${aiActive === d.filePath ? '当前对手' : '设为对手'}</button>` : ''}
        <button type="button" class="deck-del">删除</button>
      </div>`).join('');
    savedDecksEl.querySelectorAll('.saved-deck').forEach(row => {
      const d = list[Number(row.dataset.index)];
      row.querySelector('.deck-load').addEventListener('click', () => {
        if(!loadDeck(d))return;panel.dataset.panel="";
        toast(`已载入${ai ? ' AI 对手' : ''}牌组：${d.name}`);
      });
      row.querySelector('.deck-active')?.addEventListener('click', () => setActiveAi(aiActive === d.filePath ? '' : d.filePath));
      row.querySelector('.deck-del').addEventListener('click', () => deleteDeck(d.filePath));
    });
  }

  function applyAiState(data) {
    if (!data || !data.ok) return;
    aiDecks = data.decks || [];
    aiActive = data.active || '';
    window.dispatchEvent(new CustomEvent('orcAiDecksChanged', { detail: { ok: true, decks: aiDecks, active: aiActive } }));
  }

  async function refreshAiDecks() {
    if (!aiSupported) return;
    try { applyAiState(await collectionStore.aiDecks()); } catch (e) { /* 读取失败时保留现有列表 */ }
    if (deckTarget === 'ai') renderSavedDecks();
  }

  function updateTargetUi() {
    if (!aiSupported) return;
    targetBtn.textContent = deckTarget === 'ai' ? '编辑对象：AI 对手卡组' : '编辑对象：我方牌组';
    targetBtn.classList.toggle('ai', deckTarget === 'ai');
    deckPanel.classList.toggle('aiMode', deckTarget === 'ai');
    $('sortie').textContent = deckTarget === 'ai' ? '返回' : '出战';
  }

  function setDeckTarget(target, quiet) {
    if (target === 'ai' && !aiSupported) { toast('当前环境不支持 AI 对手卡组', true); return; }
    const next = target === 'ai' ? 'ai' : 'player';
    if (deckTarget === next) { updateTargetUi(); return; }
    if (dirty() && !confirm('当前牌组有未保存修改，切换编辑对象会放弃这些修改，继续？')) return;
    deckTarget = next;
    updateTargetUi();
    if (deckTarget === 'ai') refreshAiDecks();
    renderSavedDecks();
    if (!quiet) toast(deckTarget === 'ai' ? '正在编辑 AI 对手卡组' : '正在编辑我方牌组');
  }
  window.orcSetDeckTarget = target => setDeckTarget(target === 'ai' ? 'ai' : 'player', true);

  async function setActiveAi(filePath) {
    window.__orcLastOp = { type: 'ai-active', done: false, ok: false, error: '' };
    try {
      const data = await collectionStore.setActiveAi(filePath || '');
      if (!data.ok) throw new Error(data.error || '设置失败');
      applyAiState(data);
      renderSavedDecks();
      window.__orcLastOp = { type: 'ai-active', done: true, ok: true, error: '' };
      toast(aiActive ? '已设为当前 AI 对手卡组' : '已恢复默认 AI 对手卡组');
    } catch (e) {
      window.__orcLastOp = { type: 'ai-active', done: true, ok: false, error: e.message || String(e) };
      toast(e.message || String(e), true);
    }
  }

  async function saveDeck() {
    if(!deckNameInput.value.trim()){panel.dataset.panel="manage";deckNameInput.focus();return;}
    window.__orcLastOp = { type: 'save', done: false, ok: false, error: '' };
    try {
      const name = deckNameInput.value.trim();
      if (!name) { throw new Error('请先填写牌组名称'); }
      if (!deck.length) { throw new Error('牌组至少需要 1 张卡'); }
      const snapshot=deck.slice();
      if (deckTarget === 'ai') {
        if (!aiSupported) throw new Error('当前环境不支持 AI 对手卡组');
        if(aiDecks.some(d=>d.name===name) && !confirm('覆盖同名 AI 对手卡组？')) return;
        const data = await collectionStore.saveAi(name,snapshot);
        if (!data.ok) { throw new Error(data.error || '保存失败'); }
        applyAiState(data);
        renderSavedDecks();
        baseline=JSON.stringify(snapshot);
        window.__orcLastOp = { type: 'save', done: true, ok: true, error: '' };
        toast(`已保存 AI 对手卡组：${name}`);
        return;
      }
      if(savedDecks.some(d=>d.name===name) && !confirm('覆盖同名牌组？')) return;
      const data = await collectionStore.save(name,snapshot);
      if (!data.ok) { throw new Error(data.error || '保存失败'); }
      savedDecks = data.decks || [];
      renderSavedDecks();
      baseline=JSON.stringify(snapshot);
      window.dispatchEvent(new CustomEvent('orcSaved',{detail:savedDecks.find(d=>d.name===name)}));
      window.__orcLastOp = { type: 'save', done: true, ok: true, error: '' };
      toast(`已保存牌组：${name}`);
    } catch (e) {
      window.__orcLastOp = { type: 'save', done: true, ok: false, error: e.message || String(e) };
      toast(e.message || String(e), true);
    }
  }

  async function deleteDeck(filePath) {
    window.__orcLastOp = { type: 'delete', done: false, ok: false, error: '' };
    try {
      if(!window.orcChecking && !confirm('确认删除这副牌组？')) return;
      if (deckTarget === 'ai') {
        if (!aiSupported) throw new Error('当前环境不支持 AI 对手卡组');
        const removedAi = aiDecks.find(d=>d.filePath===filePath);
        const aiData = await collectionStore.removeAi(filePath);
        if (!aiData.ok) { throw new Error(aiData.error || '删除失败'); }
        applyAiState(aiData);
        renderSavedDecks();
        if(removedAi?.name===deckNameInput.value&&!dirty())loadDeck(null);
        window.__orcLastOp = { type: 'delete', done: true, ok: true, error: '' };
        toast('已删除 AI 对手卡组');
        return;
      }
      const removed=savedDecks.find(d=>d.filePath===filePath);
      const data = await collectionStore.remove(filePath);
      if (!data.ok) { throw new Error(data.error || '删除失败'); }
      savedDecks = data.decks || [];
      renderSavedDecks();
      if(removed?.name===deckNameInput.value&&!dirty())loadDeck(null);
      window.__orcLastOp = { type: 'delete', done: true, ok: true, error: '' };
      toast('已删除牌组');
    } catch (e) {
      window.__orcLastOp = { type: 'delete', done: true, ok: false, error: e.message || String(e) };
      toast(e.message || String(e), true);
    }
  }

  function ensureIndexVisible(i) {
    const row = Math.floor(i / cols);
    const top = padY + row * rowH;
    const bottom = top + cardH;
    if (top < gridWrap.scrollTop) {
      gridWrap.scrollTop = Math.max(0, top - padY);
    } else if (bottom > gridWrap.scrollTop + gridWrap.clientHeight) {
      gridWrap.scrollTop = bottom - gridWrap.clientHeight + padY;
    }
  }

  // ── 事件绑定 ────────────────────────────────────────
  // Leave vertical scrolling to the browser. Horizontal touch drags use
  // pointer capture because Android WebView does not guarantee HTML drop events.
  let gesture=null, suppressTap=false;
  function insideDeck(e){
    const r=target.getBoundingClientRect();
    return e.clientX>=r.left && e.clientX<r.right && e.clientY>=r.top && e.clientY<r.bottom;
  }
  gridInner.addEventListener('pointerdown',e=>{
    magnifier.hidden=true;
    suppressTap=false;
    const card=e.target.closest('.card');
    if(!card || e.pointerType!=='touch' || !e.isPrimary || gesture)return;
    card.setPointerCapture(e.pointerId);
    gesture={pointer:e.pointerId,id:card.dataset.id,x:e.clientX,y:e.clientY,card};
  });
  gridInner.addEventListener('pointermove',e=>{
    const g=gesture;
    if(!g || g.pointer!==e.pointerId)return;
    if(!g.ghost){
      const dx=e.clientX-g.x,dy=e.clientY-g.y;
      if(Math.abs(dx)<10 || Math.abs(dx)<Math.abs(dy))return;
      g.ghost=g.card.firstElementChild.cloneNode(true);
      g.ghost.classList.add('dragCopy');
      g.ghost.style.width=Math.min(cardW,innerHeight*.36)+'px';
      document.body.append(g.ghost);
      document.body.classList.add('dragging');
    }
    g.ghost.style.transform='translate('+e.clientX+'px,'+e.clientY+'px) translate(-50%,-70%) rotate(4deg)';
    target.classList.toggle('dropReady',insideDeck(e));
  });
  function finishTouch(e){
    const g=gesture;
    if(!g || (e.pointerId!=null && e.pointerId!==g.pointer))return;
    gesture=null;
    if(!g.ghost)return;
    suppressTap=true;
    g.ghost.remove();
    target.classList.remove('dropReady');
    document.body.classList.remove('dragging');
    if(e.type==='pointerup' && insideDeck(e)){selectCard(g.id);addToDeck(g.id);}
  }
  for(const type of ['pointerup','pointercancel','lostpointercapture','blur'])
    window.addEventListener(type,finishTouch,true);
  document.addEventListener('pointerdown',e=>{
    if(!e.target.closest('.card'))magnifier.hidden=true;
  });

  let scrollScheduled = false;
  gridWrap.addEventListener('scroll', () => {
    if (sampling || scrollScheduled) { return; }
    scrollScheduled = true;
    requestAnimationFrame(() => {
      scrollScheduled = false;
      renderVisible();
    });
  });

  function applySearchSoon() {
    clearTimeout(searchTimer);
    searchTimer = setTimeout(() => { searchTimer = 0; applyFilter(); }, 120);
  }

  searchInput.addEventListener('compositionstart', () => { composing = true; });
  searchInput.addEventListener('compositionend', () => {
    composing = false;
    query = searchInput.value;
    clearTimeout(searchTimer); searchTimer = 0;
    applyFilter();
  });
  searchInput.addEventListener('input', e => {
    if (composing || e.isComposing) { return; }
    query = searchInput.value;
    if(!query){clearTimeout(searchTimer);searchTimer=0;applyFilter();return;}
    applySearchSoon();
  });
  clearBtn.addEventListener('click', () => {
    clearTimeout(searchTimer); searchTimer = 0;
    searchInput.value = '';
    query = '';
    applyFilter();
    searchInput.focus();
  });

  typeTabs.addEventListener('click', e => {
    const btn = e.target.closest('button[data-type]');
    if (!btn) { return; }
    typeFilter = btn.dataset.type;
    typeTabs.querySelectorAll('button').forEach(b => b.classList.toggle('active', b === btn));
    applyFilter();
  });

  factionFilter.addEventListener('change', () => {
    factionValue = factionFilter.value;
    applyFilter();
  });

  sortSelect.addEventListener('change', () => {
    sortMode = sortSelect.value;
    applyFilter();
  });

  saveDeckBtn.addEventListener('click', saveDeck);
  deckNameInput.addEventListener('keydown', e => {
    if (e.key === 'Enter'&&!e.isComposing) { saveDeck(); }
  });

  document.addEventListener('keydown', e => {
    if($('app').hidden)return;
    if(e.key==='Escape'&&panel.dataset.panel){panel.dataset.panel='';e.stopImmediatePropagation();return;}
    const tag = (e.target && e.target.tagName || '').toLowerCase();
    const typing = tag === 'input' || tag === 'select' || tag === 'textarea';
    if (e.key === 'Escape') {
      if (typing) {
        if (e.target === searchInput) {
          searchInput.value = '';
          query = '';
          applyFilter();
        }
        e.target.blur();
        e.preventDefault();
      }
      return;
    }
    if (typing || tag==='button' && e.key==='Enter') { return; }
    if (e.key === '/') {
      searchInput.focus();
      e.preventDefault();
      return;
    }
    if (!filtered.length) { return; }
    const cur = Math.max(0, filtered.findIndex(c => c.id === selectedId));
    let next = cur;
    if (e.key === 'ArrowRight') { next = cur + 1; }
    else if (e.key === 'ArrowLeft') { next = cur - 1; }
    else if (e.key === 'ArrowDown') { next = cur + cols; }
    else if (e.key === 'ArrowUp') { next = cur - cols; }
    else if (e.key === 'Enter') {
      if (!mobile && selectedId && tag!=='button') { addToDeck(selectedId); }
      e.preventDefault();
      return;
    } else {
      return;
    }
    e.preventDefault();
    next = Math.max(0, Math.min(filtered.length - 1, next));
    selectedId = filtered[next].id;
    ensureIndexVisible(next);
    renderVisible();
    renderDetail();
  });

  const scheduleResize = () => {
    if (scrollScheduled) { return; }
    scrollScheduled = true;
    requestAnimationFrame(() => {
      scrollScheduled = false;
      renderVisible(true);
    });
  };
  window.addEventListener('resize', scheduleResize);
  if (typeof ResizeObserver !== 'undefined') {
    new ResizeObserver(scheduleResize).observe(gridWrap);
  }

  // ── 验证 / 调试钩子 ─────────────────────────────────
  window.__orcDebug = () => ({
    total: allCards.length,
    filtered: filtered.length,
    rendered: renderedEls.size,
    lastIndex,
    selected: selectedId,
    deck: deck.slice(),
    composing,
    query: searchInput.value,
    savedDecks: savedDecks.length,
    layout: document.body.dataset.layout,
    cols,
    lastRenderMs: Math.round(lastRenderMs * 100) / 100,
    heapMB: performance.memory ? Math.round(performance.memory.usedJSHeapSize / 1048576 * 10) / 10 : 0,
  });

  window.__orcSelectFirstWithArt = () => {
    if (!filtered.length) { return; }
    const found = filtered.findIndex(c => c.art);
    const idx = found >= 0 ? found : 0;
    selectedId = filtered[idx].id;
    gridWrap.scrollTop = Math.max(0, Math.floor(idx / cols) * rowH);
    renderVisible(true);
    renderDetail();
  };

  window.__orcStartScrollSample = (duration = 700) => {
    window.__orcScrollPerf = null;
    const max = Math.max(0, gridWrap.scrollHeight - gridWrap.clientHeight);
    const start = performance.now();
    const deltas = [];
    const renders = [];
    let prev = start;
    let frames = 0;
    sampling = true;
    const step = now => {
      if (frames > 0) { deltas.push(now - prev); }
      prev = now;
      frames++;
      const p = Math.min(1, (now - start) / Math.max(1, duration));
      gridWrap.scrollTop = max * p;
      const r0 = performance.now();
      renderVisible(true);
      renders.push(performance.now() - r0);
      if (p < 1) {
        requestAnimationFrame(step);
        return;
      }
      sampling = false;
      const sorted = deltas.slice().sort((a, b) => a - b);
      const avg = deltas.reduce((s, x) => s + x, 0) / Math.max(1, deltas.length);
      const p95 = sorted[Math.min(sorted.length - 1, Math.floor(sorted.length * 0.95))] || 0;
      const renderAvg = renders.reduce((s, x) => s + x, 0) / Math.max(1, renders.length);
      window.__orcScrollPerf = {
        frames: deltas.length,
        avgMs: Math.round(avg * 100) / 100,
        p95Ms: Math.round(p95 * 100) / 100,
        maxMs: Math.round((sorted[sorted.length - 1] || 0) * 100) / 100,
        renderAvgMs: Math.round(renderAvg * 100) / 100,
      };
    };
    requestAnimationFrame(step);
  };

  // ── 初始化 ──────────────────────────────────────────
  async function init() {
    try {
      const [cardsRes, decksRes, aiRes] = await Promise.all([
        collectionStore.cards(), collectionStore.decks(),
        aiSupported ? collectionStore.aiDecks().catch(() => null) : Promise.resolve(null),
      ]);
      allCards = cardsRes.cards || [];
      for (const c of allCards) { c._search = `${c.name} ${rules(c)} ${c.id}`.toLowerCase(); }
      cardMap = new Map(allCards.map(c => [c.id, c]));
      savedDecks = decksRes.decks || [];
      if (aiRes && aiRes.ok) { aiDecks = aiRes.decks || []; aiActive = aiRes.active || ''; }
      if (aiSupported) {
        deckTarget = new URLSearchParams(location.search).get('ai') === '1' ? 'ai' : 'player';
        updateTargetUi();
      }
      setupFilters();
      const factions = Array.from(new Set(allCards.map(c => c.faction).filter(Boolean)))
        .sort((a, b) => a.localeCompare(b, 'zh-Hans-CN'));
      factionFilter.innerHTML = '<option value="">全部阵营</option>' +
        factions.map(f => `<option value="${esc(f)}">${esc(f)}</option>`).join('');
      renderSavedDecks();
      renderDeck();
      applyFilter();
      window.__orcReady = true;
      window.refreshFaces().catch(console.error);
    } catch (e) {
      countsEl.textContent = '加载失败：' + (e.message || e);
      emptyEl.hidden = false;
      emptyEl.textContent = '加载失败：' + (e.message || e);
      console.error(e);
    }
  }

  if(window.firstLogoFrame)window.firstLogoFrame.then(init);else init();
})();
