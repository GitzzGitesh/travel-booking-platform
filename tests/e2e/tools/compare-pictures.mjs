// Compares two walks of walk-pages.mjs, picture by picture, and says where they differ. See tools/README.md.
//   node tools/compare-pictures.mjs before after
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { chromium } from '@playwright/test';

const [before, after] = process.argv.slice(2).map((name) => join(import.meta.dirname, '..', 'test-results', 'walk', name));
if (!before || !after || !existsSync(before) || !existsSync(after)) {
  console.error('Name two walks made with walk-pages.mjs --out=<name>.');
  process.exit(1);
}

const picture = (folder, name) => `data:image/png;base64,${readFileSync(join(folder, name)).toString('base64')}`;
const names = [...new Set([...readdirSync(before), ...readdirSync(after)])].filter((name) => name.endsWith('.png')).sort();

const browser = await chromium.launch();
const page = await browser.newPage();
let different = 0;
for (const name of names) {
  const result = !existsSync(join(before, name)) || !existsSync(join(after, name))
    ? 'only in one walk'
    : await page.evaluate(async (sources) => {
        const [a, b] = await Promise.all(
          sources.map(async (source) => {
            const image = new Image();
            image.src = source;
            await image.decode();
            const canvas = new OffscreenCanvas(image.width, image.height).getContext('2d');
            canvas.drawImage(image, 0, 0);
            return canvas.getImageData(0, 0, image.width, image.height);
          }),
        );
        if (a.width !== b.width || a.height !== b.height) {
          return `size ${a.width}x${a.height} -> ${b.width}x${b.height}`;
        }
        let [count, left, top, right, bottom] = [0, a.width, a.height, 0, 0];
        for (let i = 0; i < a.data.length; i += 4) {
          // Small differences are text smoothing.
          if (Math.abs(a.data[i] - b.data[i]) + Math.abs(a.data[i + 1] - b.data[i + 1]) + Math.abs(a.data[i + 2] - b.data[i + 2]) > 12) {
            const x = (i / 4) % a.width;
            const y = Math.floor(i / 4 / a.width);
            [count, left, top, right, bottom] = [count + 1, Math.min(left, x), Math.min(top, y), Math.max(right, x), Math.max(bottom, y)];
          }
        }
        return count === 0 ? '' : `${count} pixels differ, x ${left}-${right}, y ${top}-${bottom}`;
      }, [picture(before, name), picture(after, name)]);
  different += result ? 1 : 0;
  console.log(`${name}: ${result || 'the same'}`);
}
await browser.close();
console.log(`\n${different} of ${names.length} pictures differ.`);
