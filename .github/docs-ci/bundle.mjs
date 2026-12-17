import MarkdownIt from 'markdown-it';
import {readFileSync,writeFileSync} from 'node:fs';
import {posix} from 'node:path';
import {createHash} from 'node:crypto';

const markdown = new MarkdownIt();
const files = {};
const read = path => readFileSync(path,'utf8').replaceAll('\r\n','\n');
for (const path of ['docs/prompts/historical-research/coordinator.md','docs/prompts/historical-research/worker.md',
  'docs/prompts/historical-research/web-api.md','docs/historical-research/methodology.md']) {
  files[path] = read(path);
  const links = markdown.parse(files[path],{}).flatMap(t => t.children ?? []).filter(t => t.type === 'link_open');
  for (const token of links) {
    const href = decodeURIComponent(token.attrGet('href'));
    if (/^https?:/i.test(href)) continue;
    const [relative,anchor] = href.split('#');
    const target = relative ? posix.join(posix.dirname(path),relative) : path;
    if (target.startsWith('../') || posix.isAbsolute(target)) throw Error('Invalid link '+href);
    const text = read(target);
    if (!anchor) continue;
    const headings = [...text.matchAll(/^#+\s+(.+)$/gm)].map(m=>m[1].toLowerCase()
      .replace(/[^\p{L}\p{N} _-]/gu,'').replaceAll(' ','-'));
    if (!headings.includes(anchor) && !text.includes('id="'+anchor+'"')) throw Error('Broken anchor '+href);
  }
}
const data = JSON.stringify(files);
writeFileSync(process.argv[2],data);
console.log('Bundle SHA256',createHash('sha256').update(data).digest('hex'));
