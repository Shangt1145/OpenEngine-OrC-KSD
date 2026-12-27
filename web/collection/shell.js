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
    wardrobe:'M2 7L12 2L22 7V18L12 23L2 18Z M2 7L12 12L22 7 M12 12V23 M7 5L17 10',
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
  const cards=new Map();
  const cardsReady=collectionStore.cards().then(result=>{
    for(const c of result.cards)cards.set(c.id,c);
    const count=find('[data-card-count]');
    if(count)count.textContent='◆  '+cards.size+' 张';
  }).catch(console.error);
  const art=id=>collectionStore.art(id);
  const sortie=document.getElementById('sortie');
  sortie.hidden=false;
  sortie.onclick=()=>show('room');
  window.addEventListener('orcSaved',e=>{
    selectedFile=e.detail?.filePath;
    if(!selectedFile)chosen=Math.max(0,state.presets.findIndex(d=>d.name===e.detail?.name));
  });
  async function openLibrary(build,source){
    if(source!==undefined){
      await cardsReady;
      if(!window.orcLoadDeck(source))return;
    }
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
      startMatch('start:'+chosen,find('#start'));
    });
    populate();
    find('#pick'+chosen)?.scrollIntoView({block:'nearest'});
  }
  const cardTexture=k=>k==='default'?'https://table.orc.local/card-back-v2.png':'desk-'+k+'.jpg';
  const deskTexture=k=>k==='default'?'https://table.orc.local/tabletop-v2.png':k+'.jpg';
  function wardrobe(){
    let draft={...state.appearance}, saving=false;
    const dialog=document.createElement('dialog');
    dialog.id='appearanceDialog';
    dialog.setAttribute('aria-label','战场装扮');
    dialog.innerHTML=`<div class="lookPreview"><div class="lookFan"><i></i><i></i><i></i></div>
      <small>卡背与桌面预览</small></div>
      <section><h2>战场装扮</h2><label>我的卡背</label><div class="backs"></div>
      <label>桌面材质</label><div class="desks"></div>
      <label>立体桌饰</label><div class="props"></div>
      <p role="status">保存后从下一场对战生效</p>
      <footer></footer></section>`;
    shell.append(dialog);
    const q=sel=>dialog.querySelector(sel);
    function update(){
      q('.lookPreview').style.backgroundImage='linear-gradient(#13100a22,#100b0777),url("'+deskTexture(draft.Desk)+'")';
      dialog.style.setProperty('--chosen-back','url("'+cardTexture(draft.Back)+'")');
      for(const b of dialog.querySelectorAll('[data-key]'))
        b.setAttribute('aria-pressed',String(draft[b.dataset.key])===b.dataset.value);
    }
    for(const [key,group,items] of [
      ['Back','.backs',{default:'原版',star:'星徽',stripe:'条纹',crown:'王冠',red:'赤金'}],
      ['Desk','.desks',{default:'深胡桃',wood:'浅木纹',felt:'毛毡'}]]){
      for(const [value,name] of Object.entries(items)){
        const b=add(q(group),key.toLowerCase()+'-'+value,name,()=>{draft[key]=value;update();});
        b.dataset.key=key;b.dataset.value=value;
        b.style.setProperty('--swatch','url("'+(key==='Back'?cardTexture:deskTexture)(value)+'")');
      }
    }
    for(const [key,title] of [['Helmet','左下 · 钢盔'],['Knife','右上 · 军刀']]){
      const b=add(q('.props'),'toggle'+key,title,()=>{draft[key]=!draft[key];update();});
      b.dataset.key=key;b.dataset.value='true';
    }
    function close(){if(!saving){dialog.close();dialog.remove();delete window.orcAppearanceSaved;}}
    dialog.oncancel=e=>{e.preventDefault();close();};
    const footer=q('footer');
    add(footer,'resetLook','恢复默认',()=>{draft={Back:'default',Desk:'default',Helmet:true,Knife:true};update();});
    add(footer,'cancelLook','取消',close);
    add(footer,'applyLook','保存装扮',()=>{
      saving=true;
      dialog.querySelectorAll('button').forEach(b=>b.disabled=true);
      send('appearance:'+JSON.stringify(draft));
    });
    window.orcAppearanceSaved=ok=>{
      saving=false;
      if(ok){state.appearance=draft;close();return;}
      dialog.querySelectorAll('button').forEach(b=>b.disabled=false);
      q('[role=status]').textContent='保存失败，请检查装扮资源和目录权限';
    };
    update();dialog.showModal();
  }
  function renderHome(){
    if(!mobile && state.appearance)add(find('header'),'wardrobe','装扮',wardrobe);

    const board=find('.board');
    add(board,'battle','进入作战室',()=>show('room'));
    add(board,'library','收藏与组牌',()=>openLibrary(false));
    if(mobile)add(board,'studio','DIY 工坊',()=>{location.href='OrC-Mobile-DIY.html';});
    else add(board,'studio','DIY 工坊',()=>send('studio'));
    if(mobile)add(board,'battleMobile','本地对战',()=>{location.href='OrC-Mobile-Battle.html';});
  }
  let pending=false;
  function startMatch(message,button){
    if(pending)return;
    pending=true;
    button.disabled=true;
    button.textContent='正在准备对战…';
    const stage=document.createElement('dialog');
    stage.id='march';
    stage.setAttribute('aria-label','正在准备对战');
    stage.innerHTML='<div class="lookFan"><i></i><i></i><i></i></div><h2></h2><p role="status">正在准备对战</p><div class="marchTrack"></div>';
    stage.querySelector('h2').textContent=decks[chosen]?.name||'作战室';
    stage.style.setProperty('--chosen-back','url("'+cardTexture(state.appearance?.Back||'default')+'")');
    stage.oncancel=e=>e.preventDefault();
    document.body.append(stage);stage.showModal();
    requestAnimationFrame(()=>requestAnimationFrame(()=>send(message)));
  }
  window.orcMatchFinished=report=>{
    document.getElementById('march')?.remove();
    pending=false;
    if(!report){show('room');return;}
    state.report=report;
    show('report');
  };
  window.orcMatchFailed=message=>{
    document.getElementById('march')?.remove();
    pending=false;
    const button=find('#start')||find('#again');
    if(button){button.disabled=false;button.textContent=button.id==='start'?'开始对战':'再来一局';}
    let status=find('[role=alert]');
    if(!status){status=document.createElement('p');status.setAttribute('role','alert');shell.append(status);}
    status.textContent=message;
  };
  let transition=0;
  async function show(page){
    if(route==='archive'&&!window.orcLeaveDeck())return;
    const current=++transition;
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
        add(find('nav'),id,title,()=>{
          if(state.persistent && id==='home')show('home');
          else if(id==='again')startMatch(id,find('#again'));
          else send(id);
        });
      return;
    }
    if(page==='room'){
      shell.dataset.page=page;
      shell.innerHTML='<header><button id="backToHome">返回总部</button><span role="status">正在加载牌组…</span></header>';
      find('#backToHome').onclick=()=>show('home');
      try{
        const {decks:saved}=await collectionStore.decks();
        if(current!==transition || route!==page)return;
        decks=[...state.presets,...saved];
      }catch(error){
        if(current!==transition)return;
        find('[role=status]').textContent=error.message;
        add(find('header'),'retry','重试',()=>show('room'));
        return;
      }
    }else if(!decks.length)decks=[...state.presets];
    if(selectedFile)chosen=decks.findIndex(d=>d.filePath===selectedFile);
    if(!decks[chosen])chosen=0;
    shell.dataset.page=page;
    shell.innerHTML=`<header><button id="logo" aria-label="返回总部"><svg viewBox="0 0 160 160"><g>
<path fill="#f4edd8" d="M22 17H84L62 42H48V80L66 60L137 143H103L65 99L48 118H70L91 143H22Z"/>
<path fill="#ff522a" d="M73 55L101 27L91 17H142V68L128 54L95 81Z"/>
</g></svg></button><b>本地指挥官</b><span data-card-count>◆  ${cards.size || '…'} 张</span></header>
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
  function playStartup(){
    const stage=document.createElement('dialog');
    stage.id='startup';
    stage.innerHTML=`
      <video hidden muted playsinline></video>
      <canvas width="1920" height="1080"></canvas>
      <div class="insignia" hidden><div class="brandLock" role="img" aria-label="OrC-KSD"><svg id="orc-symbol" viewBox="0 0 160 160"><g id="orc-glyph">
<path id="orc-back" fill="#f4edd8" d="M22 17H84L62 42H48V80L66 60L137 143H103L65 99L48 118H70L91 143H22Z"/>
<path id="orc-dart" fill="#ff522a" d="M73 55L101 27L91 17H142V68L128 54L95 81Z"/>
</g></svg>
<svg id="orc-name" viewBox="0 0 515 100"><g fill="#f4edd8" fill-rule="evenodd">
<path d="M0 19L15 4H66L81 19V81L66 96H15L0 81ZM25 25V75H56V25Z"/>
<path d="M93 30H115V41L127 30H146V52H118V96H93Z"/>
<path d="M233 38H208V25H179V75H208V62H233V81L218 96H169L154 81V19L169 4H218L233 19Z"/>
<path fill="#ff522a" d="M243 43H276L270 59H237Z"/>
<path d="M283 4H308V38L336 4H365L328 47L368 96H337L308 59V96H283Z"/>
<path d="M370 18L384 4H440V25H394V39H428L441 52V82L427 96H369V75H417V60H384L370 46Z"/>
<path d="M452 4H499L515 20V80L499 96H452ZM476 25V75H491V25Z"/></g></svg></div></div>
      <small><kbd>空格</kbd> 跳过</small>`;
    document.body.append(stage);
    stage.showModal();
    const video=stage.querySelector('video');
    const title=stage.querySelector('.insignia');
    let phase='OpenEngine',timer;
    // Keep presentation in the same compositor as the menu, even on scaled displays.
    const canvas=stage.querySelector('canvas');
    const context=canvas.getContext('2d',{alpha:false});
    let frame;
    function paint(){
      if(phase!=='OpenEngine')return;
      context.drawImage(video,0,0,canvas.width,canvas.height);
      frame=video.requestVideoFrameCallback(paint);
    }
    function advance(expected,reason){
      if(phase!==expected)return;
      clearTimeout(timer);
      send('intro:'+phase+' '+reason);
      if(phase==='OpenEngine'){
        phase='OrC-KSD';
        if(frame!==undefined)video.cancelVideoFrameCallback(frame);
        canvas.remove();
        video.pause();
        video.removeAttribute('src');
        video.load();
        video.remove();
        title.hidden=false;
        send('intro:OrC-KSD playing');
        timer=setTimeout(()=>advance('OrC-KSD','ended'),2200);
      }else{
        phase=null;
        document.removeEventListener('keydown',skip,true);
        stage.close();
        stage.remove();
      }
    }
    function skip(e){
      if(e.isComposing || (e.code!=='Space' && e.key!==' ' && e.key!=='Escape'))return;
      e.preventDefault();
      e.stopImmediatePropagation();
      if(!e.repeat)advance(phase,'skipped');
    }
    stage.oncancel=e=>e.preventDefault();
    document.addEventListener('keydown',skip,true);
    timer=setTimeout(()=>advance('OpenEngine','timeout'),7500);
    video.onplaying=()=>{if(phase==='OpenEngine')send('intro:OpenEngine playing');};
    video.onended=()=>advance('OpenEngine','ended');
    video.onerror=()=>advance('OpenEngine','error');
    video.muted=true;
    video.src='https://intro.orc.local/OpenEngine.webm';
    frame=video.requestVideoFrameCallback(paint);
    video.play().catch(()=>advance('OpenEngine','error'));
  }
  if(state.intro)playStartup();
  await show(state.report?'report':'home');
})();
