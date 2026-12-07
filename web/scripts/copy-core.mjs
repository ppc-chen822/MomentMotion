// Copy the FFmpeg.wasm core from node_modules into public/ so it is served locally.
// Keeps the 31 MB binary out of git; `npm install` regenerates it.
import { copyFileSync, mkdirSync, existsSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const src = path.join(root, 'node_modules/@ffmpeg/core/dist/esm');
const dst = path.join(root, 'public/ffmpeg');
mkdirSync(dst, { recursive: true });
for (const name of ['ffmpeg-core.js', 'ffmpeg-core.wasm']) {
  copyFileSync(path.join(src, name), path.join(dst, name));
}
console.log('[copy-core] FFmpeg.wasm core copied to public/ffmpeg');
