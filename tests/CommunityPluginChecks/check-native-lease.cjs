const fs = require('fs');
const path = require('path');
const { chromium } = require(path.join(process.argv[2], 'playwright'));
const fixture = JSON.parse(fs.readFileSync(process.argv[3], 'utf8'));
(async () => {
  const browser = await chromium.launch({ headless: true, ...(process.argv[4] ? { executablePath: process.argv[4] } : {}) });
  try {
    const page = await browser.newPage();
    await page.setContent('<style>' + fixture.css + '</style><div id="old1">old monitor 1</div><div id="old2">old monitor 2</div><div id="new1">new monitor 1</div><div id="new2">new monitor 2</div><div id="slow">new throttled monitor</div>');
    const results = await page.evaluate(async fixture => {
      const ids = ['old1', 'old2', 'new1', 'new2', 'slow'];
      const nodes = ids.map(id => document.getElementById(id));
      // Control: the old global request counter assigns the same parity to
      // each monitor on every round. New frames come from the actual C# route.
      nodes[0].style.animation = 'adi-community-live-b 6s steps(1,end) forwards';
      nodes[1].style.animation = 'adi-community-live-a 6s steps(1,end) forwards';
      let second = 0;
      const update = () => {
        nodes[2].style.animation = fixture.frames[second][0];
        nodes[3].style.animation = fixture.frames[second][1];
        if (second % 2 === 0) nodes[4].style.animation = fixture.slowFrames[second / 2];
      };
      update();
      let disappeared = false;
      const sampling = setInterval(() => {
        if (nodes.slice(2).some(node => getComputedStyle(node).visibility !== 'visible' || +getComputedStyle(node).opacity < .99)) disappeared = true;
      }, 25);
      const updating = setInterval(() => { second++; update(); }, 1000);
      await new Promise(resolve => setTimeout(resolve, 9200));
      clearInterval(updating); clearInterval(sampling);
      const whileUpdating = nodes.map(node => getComputedStyle(node).visibility);
      await new Promise(resolve => setTimeout(resolve, 6300));
      return { disappeared, whileUpdating, afterStop: nodes.slice(2).map(node => getComputedStyle(node).visibility) };
    }, fixture);
    if (results.whileUpdating.slice(0, 2).some(s => s !== 'hidden')) throw new Error('Old multi-monitor bug not reproduced: ' + JSON.stringify(results));
    console.log('PASS Chromium reproduces old two-monitor disappearance after six seconds');
    if (results.disappeared || results.whileUpdating.slice(2).some(s => s !== 'visible')) throw new Error('Updated lease disappeared: ' + JSON.stringify(results));
    console.log('PASS both native monitor fixtures stay visible throughout nine seconds of active updates');
    console.log('PASS two-second throttled polling stays visible throughout the same interval');
    if (results.afterStop.some(s => s !== 'hidden')) throw new Error('Stopped worker guard failed: ' + JSON.stringify(results));
    console.log('PASS stale cached content still hides when updates actually stop');
    console.log(JSON.stringify(results));
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
