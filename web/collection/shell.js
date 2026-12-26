(async () => {
  const state=window.orcMenu || window.orcSnapshot;
  if(!state) return;
  const mobile=!window.orcMenu;
  const archive=document.getElementById('app');
  const shell=document.createElement('main');
  shell.id='command';
  document.body.append(shell);
  const send=value=>window.chrome.webview.postMessage(value);
  const button=(id,text,action,primary=false)=>{
    const b=document.createElement('button');
    b.id=id;b.textContent=text;b.onclick=action;
    if(primary)b.className='primary';
    return b;
  };
  let chosen=state.selected||0, decks=[], route='';
  const back=button('leaveArchive','‹  主页',()=>show('home'));
  archive.querySelector('.topbar').prepend(back);
  const cards=new Map((await collectionStore.cards()).cards.map(c=>[c.id,c]));
  const art=id=>collectionStore.art(id);
  function openLibrary(build){
    filter='all';route='archive';shell.hidden=true;archive.hidden=false;
    window.dispatchEvent(new Event('resize'));
    if(build)document.getElementById('deckName').focus();
  }
  let selectedFile, filter='all', slide=0;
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
      find('#details').disabled=empty;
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
      add(grid,'create','＋',()=>openLibrary(true)).title='组建牌组';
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
    add(tools,'edit','组牌',()=>openLibrary(true));
    add(tools,'pool','收藏',()=>openLibrary(false));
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
    const pages=[['联合兵种演习','进入作战室',()=>show('room')],['卡牌收藏',cards.size+' 张卡牌',()=>openLibrary(false)],['我的牌组',decks.length+' 副牌组',()=>openLibrary(true)]];
    const hero=add(board,'battle','',()=>pages[slide][2]());
    const dots=find('.dots');
    function switchTo(i){
      slide=i;hero.dataset.slide=i;
      hero.textContent=pages[i][0]+'\n'+pages[i][1];
      Array.from(dots.children).forEach((b,j)=>b.classList.toggle('on',i===j));
    }
    pages.forEach(([title],i)=>add(dots,'slide'+i,'',()=>switchTo(i)).ariaLabel=title);
    switchTo(slide);
    add(board,'library','收藏',()=>openLibrary(false));
    add(board,'training','训练模式',()=>show('room'));
    add(board,'edit','我的\n牌组',()=>openLibrary(true));
    add(board,'box','卡牌库',()=>openLibrary(false));
    add(board,'studio',mobile?'组牌':'工坊',()=>mobile?openLibrary(true):send('studio'));
    decks.slice(0,5).forEach((d,i)=>{
      const b=add(find('.rack'),'quick'+i,'',()=>{
        chosen=i;selectedFile=d.filePath;filter='all';show('room');
      });
      b.title=d.name;b.ariaLabel=d.name;b.append(cover(i));
    });
  }
  async function show(page){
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
      <aside></aside><div class="board">${page==='room'?
      '<nav class="modes"></nav><div class="grid"></div><div class="tools"></div><section class="selected"><h2></h2><i></i><p></p><strong>训练模式</strong></section>':
      '<div class="dots"></div><div class="rack"></div>'}</div>
      <dialog><section></section><form method="dialog"><button>关闭</button></form></dialog>`;
    find('#logo').onclick=()=>show('home');
    if(!mobile)add(find('header'),'exit','退出',()=>send('exit'));
    const rail=find('aside');
    add(rail,'playMode','开始',()=>show('room')).classList.toggle('on',page==='room');
    add(rail,'cardsMode','卡牌',()=>openLibrary(false));
    add(rail,'baseMode','总部',()=>show('home'));
    if(page==='room')renderRoom();else renderHome();
  }
  document.addEventListener('keydown',e=>{
    if(e.key!=='Escape'||e.isComposing||find('dialog[open]')||['INPUT','SELECT'].includes(e.target.tagName))return;
    if(route==='room'||route==='archive')show('home');
  });
  await show(state.report?'report':'home');
})();
