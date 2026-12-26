(async () => {
  const state=window.orcMenu || window.orcSnapshot;
  if(!state) return;
  const mobile=!window.orcMenu;
  const archive=document.getElementById('app');
  const shell=document.createElement('main');
  shell.id='command';
  document.body.append(shell);
  const send=value=>window.chrome.webview.postMessage(value);
  const icons={
    battle:'M5 3L21 12 5 21Z M9 10L13 12 9 14Z',
    library:'M8 4H20V21H8Z M5 17L2 4 6 3 M14 8V16 M10 12H18',
    studio:'M3 21L8 20 21 7 17 3 4 16Z M14 6L18 10 M5 3L2 6 7 11 M13 17L18 22 22 18 17 13',
    home:'M2 11L12 3 22 11 M5 10V21H19V10 M10 21V14H14V21',
    edit:'M3 5H11 M3 10H9 M3 15H7 M10 21L14 20 22 12 18 8 10 16Z',
    details:'M4 3H20V21H4Z M8 8H16 M8 12H16 M8 16H13'
  };
  const button=(id,text,action,primary=false)=>{
    const b=document.createElement('button');
    b.id=id;b.textContent=text;b.onclick=action;
    const path=icons[id];
    if(path)b.insertAdjacentHTML('afterbegin','<svg viewBox="0 0 24 24" aria-hidden="true"><path d="'+path+'"/></svg>');
    if(primary)b.className='primary';
    return b;
  };
  let chosen=state.selected||0, decks=[], route='';
  const back=button('leaveArchive','‹  主页',()=>show('home'));
  archive.querySelector('.topbar').prepend(back);
  const cards=new Map((await collectionStore.cards()).cards.map(c=>[c.id,c]));
  const art=id=>collectionStore.art(id);
  const sortie=document.getElementById('sortie');
  sortie.hidden=false;
  sortie.onclick=()=>show('room');
  window.addEventListener('orcSaved',e=>{
    selectedFile=e.detail?.filePath;
    if(!selectedFile)chosen=Math.max(0,state.presets.findIndex(d=>d.name===e.detail?.name));
  });
  function openLibrary(build,source){
    if(source!==undefined&&!window.orcLoadDeck(source))return;
    filter='all';route='archive';shell.hidden=true;archive.hidden=false;
    window.dispatchEvent(new Event('resize'));
    if(build)document.getElementById('deckName').focus();
  }
  let selectedFile, filter='all';
  const find=q=>shell.querySelector(q);
  function add(parent,id,text,fn){
    const b=button(id,text,fn);
    parent.append(b);
    return b;
  }
  const covers=['star','stripe','crown','red'];
  function cover(index){
    const el=document.createElement('i');
    el.className='back '+covers[index%covers.length];
    return el;
  }
  function renderRoom(){
    const grid=find('.grid'), panel=find('.selected');
    const preview=()=>{
      const deck=decks[chosen];
      panel.querySelector('h2').textContent=deck.name;
      panel.querySelector('p').textContent=deck.cardIds.length+' 张 · '+new Set(deck.cardIds).size+' 种';
      panel.querySelector('i').replaceWith(cover(chosen));
      grid.querySelectorAll('button[data-index]').forEach(b=>b.setAttribute('aria-pressed',Number(b.dataset.index)===chosen));
      const empty=filter==='custom' && decks.length===2;
      panel.hidden=empty;
      find('#details').disabled=empty;find('#edit').disabled=empty;
      find('#start').disabled=mobile||empty||!deck.cardIds.length;
    };
    const populate=()=>{
      grid.replaceChildren();
      if(filter==='custom' && chosen<2 && decks.length>2)chosen=2;
      if(filter==='preset' && chosen>=2)chosen=0;
      selectedFile=decks[chosen].filePath;
      decks.forEach((d,i)=>{
        if(filter==='preset'&&i>=2||filter==='custom'&&i<2)return;
        const b=add(grid,'pick'+i,'',()=>{
          chosen=i;selectedFile=d.filePath;preview();
        });
        b.dataset.index=i;b.title=d.name;
        const name=document.createElement('span');name.textContent=d.name;
        const count=document.createElement('small');count.textContent=(i<2?'预设':'自组')+' · '+d.cardIds.length+' 张';
        b.append(cover(i),name,count);
      });
      add(grid,'create','＋',()=>openLibrary(true,null)).title='组建牌组';
      preview();
    };
    for(const [key,title] of [['all','全部牌组'],['preset','预设牌组'],['custom','自组牌组']]){
      const b=add(find('.modes'),key,title,()=>{
        filter=key;
        find('.modes .on').classList.remove('on');b.classList.add('on');populate();
      });
      b.classList.toggle('on',filter===key);
    }
    const tools=find('.tools');
    add(tools,'home','总部',()=>show('home'));
    add(tools,'edit','编辑',()=>openLibrary(true,decks[chosen]));
    add(tools,'library','收藏',()=>openLibrary(false));
    add(tools,'details','详情',()=>{
      const dlg=find('dialog'),list=dlg.querySelector('section');
      const ids=decks[chosen].cardIds;
      list.replaceChildren();
      for(const id of new Set(ids)){
        const row=document.createElement('div');
        row.textContent=ids.filter(x=>x===id).length+' × '+(cards.get(id)?.name||id);
        list.append(row);
      }
      dlg.showModal();
    });
    add(panel,'start',mobile?'离线组牌':'开始对战',()=>{
      find('#start').disabled=true;send('start:'+chosen);
    });
    populate();
    find('#pick'+chosen)?.scrollIntoView({block:'nearest'});
  }
  function renderHome(){
    const board=find('.board');
    add(board,'battle','进入作战室',()=>show('room'));
    add(board,'library','收藏与组牌',()=>openLibrary(false));
    if(!mobile)add(board,'studio','DIY 工坊',()=>send('studio'));
  }
  async function show(page){
    if(route==='archive'&&!window.orcLeaveDeck())return;
    document.getElementById('magnifier').hidden=true;
    route=page;
    archive.hidden=true;shell.hidden=false;
    if(page==='report'){
      const r=state.report;
      shell.dataset.page='report';
      shell.style.setProperty('--scene','url("'+art('1_infantry_regiment')+'")');
      shell.innerHTML='<section class="report"><small></small><h1></h1><p></p><nav></nav></section>';
      find('small').textContent='战后报告    /    第 '+r.Turn+' 回合';
      find('h1').textContent=r.Title;
      find('p').textContent='总部耐久     我方 '+(r.Self??'—')+'   /   敌方 '+(r.Enemy??'—');
      for(const [id,title] of [['again','再来一局'],['home','返回总部'],['exit','退出游戏']])
        add(find('nav'),id,title,()=>send(id));
      return;
    }
    const saved=(await collectionStore.decks()).decks;
    if(route!==page)return;
    decks=[...state.presets,...saved];
    if(selectedFile)chosen=decks.findIndex(d=>d.filePath===selectedFile);
    if(!decks[chosen])chosen=0;
    shell.dataset.page=page;
    shell.innerHTML=`<header><button id="logo" aria-label="返回总部">★</button><b>本地指挥官</b><span>◆  ${cards.size} 张</span><span>◈  ${decks.length} 副</span></header>
      <div class="board">${page==='room'?
      '<nav class="modes"></nav><div class="grid"></div><div class="tools"></div><section class="selected"><h2></h2><i></i><p></p><strong>训练模式</strong></section>':
      ''}</div>
      <dialog><section></section><form method="dialog"><button>关闭</button></form></dialog>`;
    find('#logo').onclick=()=>show('home');
    if(!mobile)add(find('header'),'exit','退出',()=>send('exit'));
    if(page==='room'&&!mobile)add(find('header'),'studio','DIY 工坊',()=>send('studio'));
    if(page==='room')renderRoom();else renderHome();
  }
  document.addEventListener('keydown',e=>{
    if(e.key!=='Escape'||e.isComposing||find('dialog[open]')||['INPUT','SELECT'].includes(e.target.tagName))return;
    if(route==='room'||route==='archive')show('home');
  });
  await show(state.report?'report':'home');
})();
