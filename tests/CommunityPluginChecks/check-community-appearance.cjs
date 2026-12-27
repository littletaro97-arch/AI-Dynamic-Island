const fs = require('fs');
const path = require('path');
const { chromium } = require(path.join(process.argv[2], 'playwright'));
const before = JSON.parse(fs.readFileSync(process.argv[3], 'utf8'));
const after = JSON.parse(fs.readFileSync(process.argv[4], 'utf8'));
const hostRoot = process.argv[6];
const nativeCss = fs.readFileSync(path.join(hostRoot, 'experiments/native-host-patch/src/ui/svelte/fancy-toolbar/styles/global.css'), 'utf8');
const theme = fs.readFileSync(path.join(hostRoot, 'profiles/community-ui/0.1.2/theme/styles/fancy-toolbar.scss'), 'utf8');
const shared = fs.readFileSync(path.join(hostRoot, 'profiles/community-ui/0.1.2/theme/shared/buttons.scss'), 'utf8');
const index = fs.readFileSync(path.join(hostRoot, 'profiles/community-ui/0.1.2/theme/shared/index.scss'), 'utf8');
// Extract only plain declaration blocks from the current native theme; no Sass
// dependency is installed and no community files are modified.
const radius = theme.match(/&\.ft-bar-item-clickable\s*\{\s*(border-radius:[^;]+;)/)[1];
const common = shared.match(/%btn-common\s*\{([\s\S]*?)\n\s*&:/)[1];
const focus = index.match(/\*:focus-visible\s*\{[^}]+\}/)[0];
const skin = `button[data-skin="transparent"]{${common}}button[data-skin="transparent"]:hover:enabled{background-color:var(--slu-std-ui-hover-overlay)}.native-reference{${radius}}${focus}`;
(async () => {
  const browser = await chromium.launch({ headless: true, executablePath: process.argv[5] });
  try {
    async function measure(fixture, scale) {
      const context = await browser.newContext({ viewport: { width: 1280, height: 150 }, deviceScaleFactor: scale });
      const page = await context.newPage();
      await page.setContent(`<style>${nativeCss}\n${skin}\n${fixture.css}\n:root{--config-item-size:24px;--config-padding:4px;--item-padding:4px;--spacing-2xs:4px;--radius-s:4px;--system-accent-color:#1769aa;--slu-std-ui-hover-overlay:rgba(23,105,170,.2)}body{margin:0;font:14px 'Segoe UI';display:flex;align-items:center;height:48px}.ft-bar-item{height:40px;width:max-content}.native-reference{width:32px;height:32px;border:0;margin-left:20px}</style><div id="module" class="ft-bar-item" data-plugin-id="@ai-dynamic-island/community-status"><div class="ft-bar-item-content"></div></div><div class="native-reference" role="button" tabindex="0">⌁</div>`);
      await page.evaluate(payload => {
        function render(value) {
          if (Array.isArray(value)) { const f = document.createDocumentFragment(); value.forEach(v => f.append(render(v))); return f; }
          if (!value || typeof value !== 'object') { const span = document.createElement('span'); span.textContent = String(value ?? ''); return span; }
          const e = document.createElement(value['@component'] === 'Button' ? 'button' : 'div');
          if (e.tagName === 'BUTTON') e.dataset.skin = 'transparent';
          Object.entries(value.props.style || {}).forEach(([k, v]) => e.style[k] = String(v));
          e.append(render(value.props.content)); return e;
        }
        document.querySelector('.ft-bar-item-content').append(render(payload));
      }, fixture.normalSlot);
      await page.waitForTimeout(200);
      const buttons = page.locator('#module button');
      await buttons.nth(1).hover();
      const normal = await page.evaluate(() => {
        const module = document.getElementById('module'); const b = module.querySelectorAll('button')[1];
        const row = b.firstElementChild; const last = row.lastElementChild;
        const dot = getComputedStyle(last); const style = getComputedStyle(b);
        return { width: module.getBoundingClientRect().width, gap: parseFloat(getComputedStyle(row).gap), margin: parseFloat(dot.marginLeft), padding: parseFloat(getComputedStyle(module).paddingLeft), radius: style.borderRadius, nativeRadius: getComputedStyle(document.querySelector('.native-reference')).borderRadius, hover: style.backgroundColor, userSelect: getComputedStyle(b.querySelector('span')).userSelect, dotWidth: last.getBoundingClientRect().width, dotHeight: last.getBoundingClientRect().height, geometric: last.style.backgroundColor.length > 0, deviceScale: devicePixelRatio };
      });
      // A text drag should not leave a rectangular browser text selection.
      const box = await buttons.nth(1).boundingBox();
      await page.mouse.move(box.x + 5, box.y + box.height / 2); await page.mouse.down();
      await page.mouse.move(box.x + box.width - 3, box.y + box.height / 2, { steps: 10 }); await page.mouse.up();
      normal.selectedText = await page.evaluate(() => getSelection().toString());
      await buttons.first().focus(); await page.keyboard.press('Tab');
      normal.focusOutline = await page.evaluate(() => getComputedStyle(document.activeElement).outlineStyle);
      await page.evaluate(() => document.documentElement.style.setProperty('--config-item-size', '32px'));
      normal.resizedRadius = await buttons.first().evaluate(e => getComputedStyle(e).borderRadius);
      normal.resizedNativeRadius = await page.locator('.native-reference').evaluate(e => getComputedStyle(e).borderRadius);
      await context.close(); return normal;
    }
    const old = await measure(before, 1); const current = await measure(after, 1); const hidpi = await measure(after, 2);
    const near = (a, b) => Math.abs(a - b) < .02;
    if (current.radius !== current.nativeRadius || current.resizedRadius !== current.resizedNativeRadius) throw new Error('Native corner radius mismatch: ' + JSON.stringify({old,current,hidpi}));
    console.log('PASS hover hit region uses native rounded corners at both toolbar sizes');
    if (current.selectedText || current.userSelect !== 'none' || current.focusOutline !== 'solid') throw new Error('Selection or keyboard focus regression: ' + JSON.stringify(current));
    console.log('PASS text dragging leaves no rectangular text selection and keyboard focus remains visible');
    if (![current, hidpi].every(v => v.geometric && near(v.dotWidth, 6) && near(v.dotHeight, 6))) throw new Error('Official 6px dot geometry mismatch');
    console.log('PASS status circles match official 6 logical pixels at 100% and 200% DPI');
    if (!near(current.gap, old.gap * .8) || !near(current.margin, old.margin * .8) || !near(current.padding, old.padding * .8) || current.width >= old.width) throw new Error('Spacing reduction failed');
    console.log('PASS horizontal gaps, dot margin and outer padding shrink 20%, reducing actual module width');
    console.log(JSON.stringify({ before: old, after: current, hidpi }));
  } finally { await browser.close(); }
})().catch(e => { console.error(e); process.exitCode = 1; });
