// An accessibility check of Templing's demo build (-p:Demo=true, so every screen has data) with axe-core: every page,
// the list views and the main dialogs, in dark and light mode, then the pages at phone width. Prints what axe finds
// and exits 1 if it finds anything. CI runs it on every pull request (build.yml).
//
//   dotnet run --project src/Templing/Templing.csproj --launch-profile http --property:Demo=true   # the demo on :5075
//   npm install
//   node audit.mjs
//
// Options:
//   --url <address>     where the demo is (default http://localhost:5075/)
//   --only <paths>      only the screens on these pages, comma-separated, as in `pages` ("library,stats", "" for the Dashboard)
//   --json <file>       also write every problem found, with its elements, as JSON
//   --channel <name>    the installed browser to use: chrome (default), msedge…
//   --browser <path>    or a browser executable
//
// axe checks what a program can (names, roles, contrast, structure, target sizes), about half of WCAG. Using the app by
// keyboard and with a screen reader still needs a person: see DESIGN.md, Accessibility.

import puppeteer from 'puppeteer-core';
import { parseArgs } from 'node:util';
import { createRequire } from 'node:module';
import { writeFileSync } from 'node:fs';

const { values: opt } = parseArgs({
    options: {
        url: { type: 'string', default: 'http://localhost:5075/' },
        only: { type: 'string' },
        json: { type: 'string' },
        channel: { type: 'string', default: 'chrome' },
        browser: { type: 'string' },
    },
});
const base = new URL(opt.url.endsWith('/') ? opt.url : opt.url + '/');
const axePath = createRequire(import.meta.url).resolve('axe-core/axe.min.js');

// Every page, with the demo's sample ids (Services/DemoData.cs)
const pages = [
    '', 'library', 'library/demo-spain', 'library/demo-dover',
    'metronome/piece/demo-spain', 'metronome/preset/demo-preset-odd', 'metronome/free', 'timer/free', 'timer/piece/demo-wing',
    'plans', 'plans/demo-plan-warmup', 'history', 'stats', 'settings', 'not-found',
];

// Other states of a page, reached by clicks: { page, clicks, name, undo (clicks that put it back), dialog (wait for one) }
const listView = '.view-toggle .mud-toggle-item:nth-child(2)', cardView = '.view-toggle .mud-toggle-item:nth-child(1)';
const states = [
    { page: 'library', clicks: [listView], undo: [cardView], name: 'Library list view' },
    { page: 'plans', clicks: [listView], undo: [cardView], name: 'Plans list view' },
    { page: 'metronome/piece/demo-spain', clicks: ['[aria-label="Show options"]'], undo: ['[aria-label="Hide options"]'], name: 'Metronome options' },
    { page: 'timer/free', clicks: ['[aria-label="Show options"]'], undo: ['[aria-label="Hide options"]'], name: 'Timer options' },
    { page: 'library', clicks: ['button::-p-text(Add piece)'], dialog: true, name: 'piece editor' },
    { page: '', clicks: ['.appbar-log'], dialog: true, name: 'log practice' },
    { page: 'plans', clicks: ['button::-p-text(New plan)'], dialog: true, name: 'plan editor' },
    { page: 'plans/demo-plan-warmup', clicks: ['[aria-label^="More"]', '.mud-popover-open .mud-menu-item::-p-text(Edit)'], dialog: true, name: 'plan editor (a plan)' },
    { page: 'library/demo-spain', clicks: ['[aria-label^="More"]', '.mud-popover-open .mud-menu-item::-p-text(Edit)'], dialog: true, name: 'piece editor (a piece)' },
    { page: '', clicks: ['[aria-label="Keyboard shortcuts"]'], dialog: true, name: 'shortcuts' },
    { page: 'metronome/free', clicks: ['.tempo-value'], dialog: true, name: 'set tempo' },
    { page: 'timer', clicks: ['button.timer-clock'], dialog: true, name: 'set time' },
    { page: 'metronome/free', clicks: ['[aria-label="Show options"]', '.source-field input', '.mud-popover-open .source-browse'], dialog: true,
      undo: ['[aria-label="Hide options"]'], name: 'browse pieces' },
];

const browser = await puppeteer.launch({
    headless: true,
    ...(opt.browser ? { executablePath: opt.browser } : { channel: opt.channel }),
    defaultViewport: { width: 1280, height: 900 },
    // Ubuntu runners don't let Chrome make its sandbox
    args: process.env.CI ? ['--no-sandbox'] : [],
});
const [page] = await browser.pages();
const pause = ms => new Promise(r => setTimeout(r, ms));

/** Waits for Blazor to draw the page, its charts included. */
async function ready() {
    await page.waitForSelector('.mud-layout', { timeout: 30000 });
    await page.waitForFunction(() => [...document.querySelectorAll('.viz')].every(v => v.querySelector('.viz-empty, svg')),
        { timeout: 15000, polling: 100 }).catch(() => {});
    await pause(500);
}

/** Moves within the app (a reload would seed the demo again and lose the theme). */
async function go(path) {
    await page.evaluate(url => Blazor.navigateTo(url), new URL(path, base).href);
    await ready();
    await page.evaluate(() => window.scrollTo(0, 0));
}

async function clickAll(selectors) {
    for (const c of selectors) {
        await (await page.waitForSelector(c, { visible: true, timeout: 5000 })).click();
        await pause(300);
    }
    // off the control, so its tooltip closes rather than being checked as content
    await page.mouse.move(1, page.viewport().height - 1);
    await pause(300);
}

async function audit() {
    if (!await page.evaluate(() => typeof axe !== 'undefined')) await page.addScriptTag({ path: axePath });
    return page.evaluate(async () => {
        const r = await axe.run(document, {
            runOnly: { type: 'tag', values: ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa', 'best-practice'] },
            resultTypes: ['violations'],
        });
        return r.violations.map(v => ({
            id: v.id, impact: v.impact, help: v.help,
            nodes: v.nodes.map(n => ({ target: n.target.join(' '), summary: n.failureSummary, html: n.html.slice(0, 200) })),
        }));
    });
}

const found = new Map();   // rule id → { help, impact, where: Map(target → { html, summary, screens: Set }) }
let screens = 0;
function record(screen, violations) {
    screens++;
    for (const v of violations) {
        const rule = found.get(v.id) ?? found.set(v.id, { help: v.help, impact: v.impact, where: new Map() }).get(v.id);
        for (const n of v.nodes) {
            const at = rule.where.get(n.target) ?? rule.where.set(n.target, { html: n.html, summary: n.summary, screens: new Set() }).get(n.target);
            at.screens.add(screen);
        }
    }
}
let failed = 0;
function couldnt(what, e) {
    failed++;
    console.warn(`  couldn't check ${what}: ${e.message.split('\n')[0]}`);
}

await page.goto(base.href);
await ready();
const only = opt.only?.split(',');
const wanted = p => !only || only.includes(p);

for (const mode of ['dark', 'light']) {
    if (mode === 'light') await page.click('[aria-label="Toggle dark mode"]');
    for (const path of pages.filter(wanted)) {
        await go(path);
        record(`${mode} /${path}`, await audit());
    }
    for (const s of states.filter(s => wanted(s.page))) {
        await go(s.page);
        try {
            await clickAll(s.clicks);
            if (s.dialog) await page.waitForSelector('.mud-dialog', { visible: true, timeout: 5000 });
            await pause(400);
            record(`${mode} ${s.name}`, await audit());
        } catch (e) {
            couldnt(`the ${s.name} (${mode})`, e);
        }
        if (s.dialog) {
            await page.keyboard.press('Escape');
            await pause(400);
        }
        if (s.undo) await clickAll(s.undo).catch(() => {});
    }
}

// phones: the pages again at 375 px (light mode, from above), where the layout and target sizes change
await page.setViewport({ width: 375, height: 812, isMobile: true, hasTouch: true });
for (const path of pages.filter(wanted)) {
    await go(path);
    record(`phone /${path}`, await audit());
}
await browser.close();

let count = 0;
for (const [id, rule] of found) {
    console.log(`\n${id} (${rule.impact}): ${rule.help}`);
    for (const [target, at] of rule.where) {
        count++;
        const on = [...at.screens];
        console.log(`  ${target}\n    ${at.html}\n    ${at.summary.split('\n').slice(1).join(' ').trim()}\n    on ${on.slice(0, 4).join(', ')}${on.length > 4 ? ` and ${on.length - 4} more` : ''}`);
    }
}
console.log(count ? `\n${count} problem(s) in ${found.size} rule(s), over ${screens} screens.` : `\nNo problems found on ${screens} screens.`);
if (failed) console.log(`${failed} screen(s) couldn't be reached (above): check their selectors.`);
if (opt.json) writeFileSync(opt.json, JSON.stringify(Object.fromEntries([...found].map(([id, r]) =>
    [id, { ...r, where: Object.fromEntries([...r.where].map(([t, a]) => [t, { ...a, screens: [...a.screens] }])) }])), null, 2));
process.exitCode = count || failed ? 1 : 0;
