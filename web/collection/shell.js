(async () => {
  const state=window.orcMenu || window.orcSnapshot;
  if(!state) return;
  if(window.firstLogoFrame)await window.firstLogoFrame;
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
  let chosen=state.selected||0, decks=[], route='', aiDecks=[], aiActive='';
  const aiLabel=()=>{
    const active=aiDecks.find(d=>d.filePath===aiActive);
    return 'AI 对手：'+(active?active.name+' · '+active.cardIds.length+' 张':'默认（联合兵种）');
  };
  window.addEventListener('orcAiDecksChanged',e=>{
    if(!e.detail||!e.detail.ok)return;
    aiDecks=e.detail.decks||[];aiActive=e.detail.active||'';
    const ai=find('#aiDeck');if(ai)ai.textContent=aiLabel();
  });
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
  async function openLibrary(build,source,target){
    if(window.orcSetDeckTarget)window.orcSetDeckTarget(target==='ai'?'ai':'player');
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
    if(!mobile){
      const k=outfit(index).Back;
      if(k.length===64)library().then(db=>el.style.backgroundImage='url("'+asset(k,db)+'")');
      else el.style.backgroundImage='url("'+cardTexture(k)+'")';
    }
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
      const ai=find('#aiDeck');if(ai)ai.textContent=aiLabel();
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
    if(!mobile)add(tools,'deckLook','装扮',()=>wardrobe(deckKey(chosen)));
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
    if(!mobile&&collectionStore.aiDecks){
      const aiBtn=add(panel,'aiDeck','',()=>openLibrary(true,aiDecks.find(d=>d.filePath===aiActive)||null,'ai'));
      aiBtn.title='选择或编辑 AI 对手卡组';
    }
    add(panel,'start',mobile?'离线组牌':'开始对战',()=>{
      startMatch('start:'+chosen,find('#start'));
    });
    populate();
    find('#pick'+chosen)?.scrollIntoView({block:'nearest'});
  }
  const looks={}, original={Back:'default',Desk:'default',Hq:'default',Helmet:true,Knife:true,Left:'BritishBroadieHelmetMK1',Right:'USA_Kabar_Knife'};
  const deckKey=i=>i<2?'preset-'+i:decks[i]?.filePath;
  const outfit=i=>looks[deckKey(i)]||looks['']||original;
  const texture=name=>'https://table.orc.local/'+encodeURIComponent(name);
  let catalog;
  const library=()=>catalog??=fetch('looks.json').then(r=>r.json());
  const asset=(k,db)=>texture(db.images[k][2]);
  const cardTexture=(k,db)=>db?.images[k]?asset(k,db):k==='default'?texture('card-back-v2.png'):'desk-'+k+'.jpg';
  const deskTexture=(k,db)=>db?.images[k]?asset(k,db):k==='default'?texture('tabletop-v2.png'):k+'.jpg';
  if(!mobile){
    const ready=new Promise(resolve=>window.receiveLooks=all=>{Object.assign(looks,all);resolve();});
    send('looks');await ready;
    if(Object.values(looks).some(o=>o.Back.length===64))await library().catch(console.error);
  }
  async function wardrobe(key=''){
    if(find('#appearanceDialog'))return;
    const db=await library().catch(()=>null);
    if(!db){alert('装扮目录加载失败，请检查游戏文件。');return;}
    if(find('#appearanceDialog'))return;
    let draft={...original,...(looks[key]||looks[''])}, saving=false, inherit=false;
    const dialog=document.createElement('dialog');
    dialog.id='appearanceDialog';
    dialog.innerHTML=`<div class="lookPreview"><canvas></canvas><div class="lookFan"><i></i><i></i><i></i></div>
      <img class="hqSample" alt="总部"><small>拖动旋转桌饰 · 滚轮缩放</small></div>
      <section><h2></h2><div class="categories"></div><div class="quick"><div class="backs"></div><div class="desks"></div></div>
      <div class="lookup"><input placeholder="搜索资源名称" aria-label="搜索资源"><button id="prevLook">‹</button><output></output><button id="nextLook">›</button></div>
      <div class="swatches"></div><div class="props"></div><p role="status"></p><footer></footer></section>`;
    shell.append(dialog);
    const q=sel=>dialog.querySelector(sel);
    q('h2').textContent=key?'牌组 · '+decks[chosen].name:'全局战场装扮';
    let tab='Back',page=0;
    const preview=await import('./preview.js').then(m=>m.scene(q('canvas'),db.models,texture)).catch(console.error);
    if(!preview)q('small').textContent='3D 预览不可用';
    const info=()=>q('[role=status]').textContent=inherit?'保存后跟随全局装扮':key?'仅应用于当前牌组':'未独立设置的牌组共用此装扮';
    function update(changed=true){
      if(changed)inherit=false;
      info();
      q('.lookPreview').style.backgroundImage='linear-gradient(#13100a22,#100b0777),url("'+deskTexture(draft.Desk,db)+'")';
      dialog.style.setProperty('--chosen-back','url("'+cardTexture(draft.Back,db)+'")');
      q('img').src=draft.Hq==='default'?texture('hq-map-v2.png'):asset(draft.Hq,db);
      for(const b of dialog.querySelectorAll('[data-key]'))
        b.setAttribute('aria-pressed',String(draft[b.dataset.key])===b.dataset.value);
      q('#leftProp').value=draft.Left;q('#rightProp').value=draft.Right;
      preview?.set(draft.Helmet?draft.Left:null,draft.Knife?draft.Right:null);
    }
    function choice(group,field,k,label,id,url){
      const b=add(group,id,label,()=>{draft[field]=k;update();});
      b.dataset.key=field;b.dataset.value=k;b.title=label;
      b.style.setProperty('--swatch','url("'+url+'")');
    }
    for(const [k,label] of Object.entries({default:'原版',star:'星徽',stripe:'条纹',crown:'王冠',red:'赤金'}))
      choice(q('.backs'),'Back',k,label,'back-'+k,cardTexture(k,db));
    for(const [k,label] of Object.entries({default:'深胡桃',wood:'浅木纹',felt:'毛毡'}))
      choice(q('.desks'),'Desk',k,label,'desk-'+k,deskTexture(k,db));
    function list(){
      defaultHq.hidden=tab!=='Hq';q('.backs').hidden=tab!=='Back';q('.desks').hidden=tab!=='Desk';
      const term=q('input').value.trim().toLowerCase();
      const entries=Object.entries(db.images).filter(([,v])=>v[0]===tab&&v[1].toLowerCase().includes(term));
      const pages=Math.max(1,Math.ceil(entries.length/5));
      page=Math.max(0,Math.min(page,pages-1));
      q('output').textContent=(page+1)+' / '+pages;
      q('#prevLook').disabled=!page;q('#nextLook').disabled=page===pages-1;
      q('.swatches').replaceChildren();
      entries.slice(page*5,page*5+5).forEach(([k,v],i)=>choice(q('.swatches'),tab,k,v[1].replaceAll('_',' '),'asset'+i,asset(k,db)));
      for(const b of q('.categories').children)b.setAttribute('aria-pressed',b.id===tab+'Tab');
      if(!entries.length)q('.swatches').textContent='没有匹配的资源';
      update(false);
    }
    for(const [field,name] of [['Back','卡背'],['Hq','总部'],['Desk','桌布']])
      add(q('.categories'),field+'Tab',name+' · '+Object.values(db.images).filter(v=>v[0]===field).length,()=>{tab=field;page=0;q('input').value='';list();});
    const defaultHq=add(q('.quick'),'hqDefault','恢复地图总部',()=>{draft.Hq='default';update();});
    q('input').oninput=()=>{page=0;list();};
    q('#prevLook').onclick=()=>{page--;list();};q('#nextLook').onclick=()=>{page++;list();};
    for(const [field,flag,title] of [['Left','Helmet','左下'],['Right','Knife','右上']]){
      const b=add(q('.props'),'toggle'+flag,title,()=>{draft[flag]=!draft[flag];update();});
      b.dataset.key=flag;b.dataset.value='true';
      const select=document.createElement('select');select.id=field.toLowerCase()+'Prop';select.ariaLabel=title+'桌饰';
      for(const [model,title] of Object.entries({BritishBroadieHelmetMK1:'英 · 钢盔',USA_Kabar_Knife:'美 · 军刀',JapaneseBugleHorn:'日 · 军号',German_m39Einhandgranate:'德 · 手雷','soviet_NR-40_Knife':'苏 · 侦察刀'}))
        select.add(new Option(title,model));
      select.onchange=()=>{draft[field]=select.value;draft[flag]=true;update();};q('.props').append(select);
    }
    function close(){if(!saving){preview?.dispose();dialog.close();dialog.remove();delete window.orcAppearanceSaved;}}
    dialog.oncancel=e=>{e.preventDefault();close();};
    add(q('footer'),'resetLook',key?'跟随全局':'恢复默认',()=>{inherit=!!key;draft={...(key?looks['']:original)};update(false);});
    add(q('footer'),'cancelLook','取消',close);
    add(q('footer'),'applyLook','保存装扮',()=>{
      saving=true;dialog.querySelectorAll('button,select,input').forEach(b=>b.disabled=true);
      send('appearance:'+JSON.stringify({key,look:inherit?null:draft}));
    });
    window.orcAppearanceSaved=ok=>{
      saving=false;
      if(ok){if(inherit)delete looks[key];else looks[key]=draft;close();if(key)renderCards();return;}
      dialog.querySelectorAll('button,select,input').forEach(b=>b.disabled=false);
      q('[role=status]').textContent='保存失败，请检查装扮资源和目录权限';
    };
    dialog.showModal();list();
  }
  function renderCards(){
    find('.selected i')?.replaceWith(cover(chosen));
    shell.querySelectorAll('[data-index] i').forEach(i=>i.replaceWith(cover(+i.closest('[data-index]').dataset.index)));
  }
  function renderHome(){
    if(!mobile && state.appearance)add(find('header'),'wardrobe','装扮',()=>wardrobe());

    const board=find('.board');
    add(board,'battle','进入作战室',()=>show('room'));
    add(board,'library','收藏与组牌',()=>openLibrary(false));
    if(mobile)add(board,'studio','DIY 工坊',()=>{location.href='OrC-Mobile-DIY.html';});
    else add(board,'studio','DIY 工坊',()=>send('studio'));
    if(mobile)add(board,'battleMobile','本地对战',()=>{location.href='OrC-Mobile-Battle.html';});
  }
  let pending=false;
  async function startMatch(message,button){
    if(pending)return;
    pending=true;
    button.disabled=true;
    button.textContent='正在准备对战…';
    const stage=document.createElement('dialog');
    stage.id='march';
    stage.setAttribute('aria-label','正在准备对战');
    stage.innerHTML='<div class="lookFan"><i></i><i></i><i></i></div><h2></h2><p role="status">正在准备对战</p><div class="marchTrack"></div>';
    stage.querySelector('h2').textContent=decks[chosen]?.name||'作战室';
    const selected=outfit(chosen);
    const db=await library().catch(()=>null);
    stage.style.setProperty('--chosen-back','url("'+cardTexture(selected.Back,db)+'")');
    stage.style.backgroundImage='radial-gradient(ellipse,#2e261bb0,#0f0f0efa),url("'+deskTexture(selected.Desk,db)+'")';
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
        const [{decks:saved},aiState]=await Promise.all([
          collectionStore.decks(),
          (!mobile&&collectionStore.aiDecks)?collectionStore.aiDecks().catch(()=>null):Promise.resolve(null)
        ]);
        if(current!==transition || route!==page)return;
        decks=[...state.presets,...saved];
        if(aiState&&aiState.ok){aiDecks=aiState.decks||[];aiActive=aiState.active||'';}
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
  await show(state.report?'report':'home');
})();
