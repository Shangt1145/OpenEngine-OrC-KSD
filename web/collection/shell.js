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
    route='archive';shell.hidden=true;archive.hidden=false;
    window.dispatchEvent(new Event('resize'));
    if(build)document.getElementById('deckName').focus();
  }
  async function show(page){
    route=page;
    archive.hidden=true;shell.hidden=false;
    if(page!=='report'){
      decks=[...state.presets,...(await collectionStore.decks()).decks];
      if(!decks[chosen])chosen=0;
    }
    const deck=decks[chosen];
    const heading={home:'指挥部',room:'作战室',decks:'选择牌组',report:'战后报告'}[page];
    shell.innerHTML='<header><strong>OrC <i>/</i> KSD</strong><span></span></header><section class="orders"><small></small><h1></h1><div class="brief"></div><nav></nav></section><footer></footer>';
    const find=q=>shell.querySelector(q);
    find('header span').textContent=heading;
    const nav=find('nav'),brief=find('.brief'),footer=find('footer');
    const hero=page==='report'?'1_infantry_regiment':'swordfish_mk_i';
    shell.style.setProperty('--scene','url("'+art(hero)+'")');
    shell.dataset.page=page;
    const label=(sub,title)=>{find('small').textContent=sub;find('h1').textContent=title;};
    if(page==='home'){
      label('单人模式   /   联合兵种','前线指挥部');
      brief.textContent=decks.length+' 副牌组    ·    '+cards.size+' 张卡牌';
      nav.append(button('battle','进入作战室    →',()=>show('room'),true));
      footer.append(button('library','卡牌收藏',()=>openLibrary(false)),button('edit','我的牌组',()=>openLibrary(true)));
      if(!mobile)footer.append(button('studio','DIY 工坊  ↗',()=>send('studio')),button('exit','退出游戏',()=>send('exit')));
    } else if(page==='report'){
      const r=state.report;
      label('战后报告    /    第 '+r.Turn+' 回合',r.Title);
      brief.textContent='总部耐久      我方  '+(r.Self??'—')+'     /     敌方  '+(r.Enemy??'—');
      nav.append(button('again','再来一局    ↻',()=>send('again'),true),button('home','返回指挥部',()=>send('home')));
      footer.append(button('exit','退出游戏',()=>send('exit')));
    } else if(page==='room'){
      label('对手   /   AI 联合兵种',deck.name);
      brief.textContent=deck.cardIds.length+' 张    ·    '+new Set(deck.cardIds).size+' 种    ·    我方先手';
      nav.append(button('choose','更换牌组',()=>show('decks')));
      const start=button('start',mobile?'离线版仅支持组牌':'开始对战    →',()=>send('start:'+chosen),true);
      start.disabled=mobile;nav.append(start);
      footer.append(button('home','‹  返回指挥部',()=>show('home')),button('edit','编辑牌组',()=>openLibrary(true)));
    } else {
      label('选择后返回作战室','出战牌组');
      const list=document.createElement('div');list.className='deckChoices';
      decks.forEach((d,i)=>{
        const b=button('pick'+i,d.name,()=>{chosen=i;show('room');},i===chosen);
        const info=document.createElement('span');
        info.textContent=(i<2?'预设':'自组')+'   /   '+d.cardIds.length+' 张';
        b.append(info);list.append(b);
      });
      brief.append(list);
      footer.append(button('cancel','‹  返回作战室',()=>show('room')));
    }
    if(page!=='report'){
      const rail=document.createElement('aside');
      const play=button('playMode','开始',()=>show('room'),page!=='home');
      rail.append(play,button('cardsMode','卡牌',()=>openLibrary(false)),button('baseMode','总部',()=>show('home'),page==='home'));
      shell.append(rail);
      const covers=page==='room'? [deck]:decks;
      const grid=find('.deckChoices')||document.createElement('div');
      grid.className='deckChoices';
      covers.forEach((d,i)=>{
        const b=grid.children[i]||button('cover'+i,d.name,()=>show('decks'));
        const front=document.createElement('div');
        front.className='cover';
        front.dataset.back=(page==='room'?chosen:i)%3;
        b.prepend(front);
        if(!b.parentNode)grid.append(b);
      });
      if(page==='room'){
        find('.orders').prepend(grid);
        brief.append(document.createElement('hr'),document.createTextNode('训练模式   /   联合兵种'));
      }
      if(page==='home'){
        find('h1').textContent='联合兵种演习';
        find('small').textContent='训练模式';
        find('header').append(button('profile','本地指挥官',()=>openLibrary(true)));
      }
    }
    shell.scrollTop=0;
  }
  document.addEventListener('keydown',e=>{
    if(e.key==='Escape' && !e.isComposing && !['INPUT','SELECT'].includes(e.target.tagName)){
      if(route==='decks')show('room');
      else if(route==='archive'||route==='room')show('home');
    }
  });
  await show(state.report?'report':'home');
})();
