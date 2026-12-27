const fs = require('fs');
const path = require('path');
const { chromium } = require(path.join(process.argv[2], 'playwright'));
const fixture = JSON.parse(fs.readFileSync(process.argv[3], 'utf8'));
const nativeCss = fs.readFileSync(process.argv[5], 'utf8');
(async () => {
  const browser = await chromium.launch({ headless: true, executablePath: process.argv[4] });
  try {
    const page = await browser.newPage({ viewport: { width: 1280, height: 200 } });
    await page.setContent(`<style>${nativeCss}\n${fixture.css}\n:root{--config-item-size:24px;--config-padding:4px;--config-margin:0px;--item-padding:4px;--spacing-2xs:4px}body{margin:0;font:14px Arial}.ft-bar{box-sizing:border-box;width:1280px}</style><div class="ft-bar"><div class="ft-bar-container ft-bar-left"><div id="left"></div></div><div class="ft-bar-container ft-bar-center"><div class="ft-bar-item" data-plugin-id="@ai-dynamic-island/community-status" style="min-width:0;max-width:min(680px,46vw);overflow:hidden;color:inherit"><div class="ft-bar-item-content"></div></div></div><div class="ft-bar-container ft-bar-right"><div id="right"></div></div></div>`);
    const result = await page.evaluate(async fixture => {
      const host = document.querySelector('.ft-bar-item-content');
      const module = document.querySelector('.ft-bar-item');
      const bar = document.querySelector('.ft-bar');
      const groups = [...bar.querySelectorAll('.ft-bar-container')];
      function node(value) {
        if (Array.isArray(value)) { const fragment = document.createDocumentFragment(); value.forEach(v => fragment.append(node(v))); return fragment; }
        if (!value || typeof value !== 'object') { const span = document.createElement('span'); span.textContent = String(value ?? ''); return span; }
        const el = document.createElement(value['@component'] === 'Button' ? 'button' : 'div');
        for (const [key, val] of Object.entries(value.props.style || {})) el.style[key] = String(val);
        el.append(node(value.props.content)); return el;
      }
      async function show(value, legacy = false) {
        host.replaceChildren(legacy ? document.createTextNode('Codex 待回答') : node(value));
        bar.dataset.compact = 'false';
        await new Promise(requestAnimationFrame);
        const widths = groups.map(g => g.getBoundingClientRect().width);
        const style = getComputedStyle(bar);
        const available = bar.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight);
        // Current native responsive-layout.ts contract, kept outside our plugin.
        bar.dataset.compact = String(2 * Math.max(widths[0], widths[2]) + widths[1] > available + .5);
        await new Promise(requestAnimationFrame);
        const rect = module.getBoundingClientRect();
        return { width: rect.width, center: rect.x + rect.width / 2, compact: bar.dataset.compact };
      }
      document.getElementById('left').style.width = '160px';
      document.getElementById('right').style.width = '160px';
      const normal = await show(fixture.normalSlot);
      const attention = await show(fixture.attentionSlot);
      const notice = await show(fixture.noticeSlot);
      const available = bar.clientWidth - 16;
      document.getElementById('left').style.width = `${(available - normal.width - 8) / 2 + 45}px`;
      const legacyAttention = await show(null, true);
      const crowdedNormal = await show(fixture.normalSlot);
      const crowdedAttention = await show(fixture.attentionSlot);
      const crowdedNotice = await show(fixture.noticeSlot);
      return { normal, attention, notice, legacyAttention, crowdedNormal, crowdedAttention, crowdedNotice };
    }, fixture);
    const close = (a, b) => Math.abs(a - b) < 1;
    if (![result.attention, result.notice].every(r => close(r.width, result.normal.width) && close(r.center, result.normal.center))) throw new Error('Stable center slot failed: ' + JSON.stringify(result));
    console.log('PASS actual quota, attention and long-notice payloads share one width and center');
    if (result.legacyAttention.compact === result.crowdedNormal.compact || close(result.legacyAttention.center, result.crowdedNormal.center)) throw new Error('Native compact-switch displacement was not reproduced: ' + JSON.stringify(result));
    console.log('PASS native CSS reproduces legacy content-width displacement near compact threshold');
    if (![result.crowdedAttention, result.crowdedNotice].every(r => close(r.width, result.crowdedNormal.width) && close(r.center, result.crowdedNormal.center) && r.compact === result.crowdedNormal.compact)) throw new Error('Compact layout still shifts on content: ' + JSON.stringify(result));
    console.log('PASS notification changes preserve module position even under native compact layout');
    console.log(JSON.stringify(result));
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
