// Loaded by the desktop host only on a normal cold start.
window.startOrcIntro=()=>{
  const send=value=>window.chrome.webview.postMessage(value);
  let release;
  window.firstLogoFrame=new Promise(resolve=>{release=resolve;});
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
    let frame,painted=false;
    function paint(){
      if(phase!=='OpenEngine')return;
      context.drawImage(video,0,0,canvas.width,canvas.height);
      if(!painted){
        painted=true;
        send('intro:OpenEngine first-frame');
        requestAnimationFrame(()=>requestAnimationFrame(release));
      }
      frame=video.requestVideoFrameCallback(paint);
    }
    function advance(expected,reason){
      if(phase!==expected)return;
      clearTimeout(timer);
      send('intro:'+phase+' '+reason);
      if(phase==='OpenEngine'){
        release();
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
  playStartup();
};
