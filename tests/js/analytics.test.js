// The analytics fold in index.html (templingUmami, Umami's data-before-send) over every page's address in
// tests/contracts/routes.json (Routes.Page, held to the list by RoutesTests): no id in an address may reach Umami.
// The function is taken out of index.html as it is, so this tests what ships.
import { describe, it, expect } from 'vitest';
import contract from '../contracts/routes.json';
import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const html = readFileSync(join(dirname(fileURLToPath(import.meta.url)), '../../src/Templing/wwwroot/index.html'), 'utf8');

const source = html.match(/function templingUmami\(type, payload\) \{[\s\S]*?\n {8}\}/);
const templingUmami = new Function(`var templingAnalyticsOn = true; return ${source[0]};`)();

const site = 'https://lykaiosnz.github.io/templing';
const ID = 'SECRET-ID';
// a template with every {Parameter} filled in with an id that mustn't survive
const address = template => site + template.replace(/\{(\w+)\}/g, (_, name) => `${ID}-${name}`);
const fold = url => templingUmami('pageview', { url, referrer: url }).url;

describe('the analytics fold', () => {
    it('is found in index.html', () => expect(source).not.toBeNull());

    it.each(contract.templates)('sends %s without its ids', template => {
        const sent = fold(address(template));
        expect(sent).not.toContain(ID);
        expect(sent.startsWith(site)).toBe(true);
    });

    it.each(contract.templates)('sends %s/ (a trailing slash) without its ids', template => {
        expect(fold(address(template) + '/')).not.toContain(ID);
    });

    it.each(contract.templates.filter(t => !t.includes('{')))('sends %s as it is', template => {
        expect(fold(site + template)).toBe(site + template);
    });

    it('keeps each kind of address apart', () => {
        expect(fold(address('/library/{Id}'))).toBe(`${site}/library/:id`);
        expect(fold(address('/metronome/piece/{PieceId}/{SectionId}'))).toBe(`${site}/metronome/piece/:id/:section`);
        expect(fold(address('/timer/piece/{PieceId}'))).toBe(`${site}/timer/piece/:id`);
    });

    it('drops the query and fragment, from the referrer too', () => {
        const sent = templingUmami('pageview', { url: `${site}/library?q=${ID}#${ID}`, referrer: `${site}/pair#${ID}` });
        expect(sent.url).toBe(`${site}/library`);
        expect(sent.referrer).toBe(`${site}/pair`);
    });
});
