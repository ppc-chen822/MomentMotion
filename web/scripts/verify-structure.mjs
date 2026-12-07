// Verify the byte structure of a Motion Photo JPEG. Works on both desktop and web output.
// Usage: node scripts/verify-structure.mjs <file.jpg> [more.jpg ...]
import { readFileSync } from 'node:fs';

function readInt(b, o, n) { let r = 0; for (let i = 0; i < n; i++) r = r * 256 + b[o + i]; return r; }

function parseJpeg(buf) {
  if (buf[0] !== 0xff || buf[1] !== 0xd8) throw new Error('not JPEG (SOI)');
  let p = 2;
  const segments = [];
  while (p + 4 <= buf.length) {
    if (buf[p] !== 0xff) break;
    const marker = buf[p + 1];
    if (marker === 0xd9) { segments.push({ marker: 'EOI', offset: p }); p += 2; break; }
    const len = (buf[p + 2] << 8) | buf[p + 3];
    const name = marker === 0xe1 ? 'APP1' : marker === 0xe4 ? 'APP4' : marker === 0xe0 ? 'APP0' : marker === 0xda ? 'SOS' : `0x${marker.toString(16)}`;
    segments.push({ marker: name, offset: p, length: len, dataStart: p + 4 });
    if (marker === 0xda) {
      // Scan entropy data until EOI.
      while (p + 1 < buf.length && !(buf[p] === 0xff && buf[p + 1] === 0xd9)) p++;
      segments.push({ marker: 'EOI', offset: p });
      p += 2;
      break;
    }
    p += 2 + len;
    if (marker === 0xe1 && buf[p - len - 1] === 0xe1 && buf[p - len] === 0xff) {
      // check for XMP identifier
    }
  }
  return { segments, eoi: p, jpegEnd: p };
}

function walkBoxes(buf, start, end, depth = 0, out = []) {
  let p = start;
  while (p + 8 <= end) {
    let size = readInt(buf, p, 4);
    const type = String.fromCharCode(buf[p + 4], buf[p + 5], buf[p + 6], buf[p + 7]);
    let header = 8;
    if (size === 1) { size = readInt(buf, p + 8, 8); header = 16; }
    if (size === 0) size = end - p;
    if (size < header || p + size > end) { out.push({ depth, type, size, invalid: true }); break; }
    const container = ['moov', 'trak', 'mdia', 'minf', 'stbl', 'edts', 'dinf', 'mvex', 'moof', 'traf'].includes(type);
    out.push({ depth, type, size, offset: p });
    if (container) walkBoxes(buf, p + header, p + size, depth + 1, out);
    p += size;
  }
  return out;
}

for (const file of process.argv.slice(2)) {
  console.log('\n===', file);
  const buf = readFileSync(file);
  console.log('total bytes', buf.length);
  const jpeg = parseJpeg(buf);
  console.log('JPEG segments:', jpeg.segments.map((s) => `${s.marker}@${s.offset}${s.length ? '(' + s.length + ')' : ''}`).join('  '));

  // Find XMP and read Item:Length.
  const xmpSeg = jpeg.segments.find((s) => s.marker === 'APP1' && s.length > 100);
  if (xmpSeg) {
    const xmp = buf.subarray(xmpSeg.dataStart, xmpSeg.offset + 2 + xmpSeg.length).toString('utf8');
    const lenMatch = xmp.match(/Item:Length="(\d+)"/);
    console.log('XMP MotionPhoto=1:', /GCamera:MotionPhoto="1"/.test(xmp), ' Item:Length:', lenMatch ? lenMatch[1] : 'MISSING');
    if (lenMatch) {
      const declared = Number(lenMatch[1]);
      const actual = buf.length - jpeg.jpegEnd;
      console.log(`MP4 length: declared=${declared} actual=${actual} ${declared === actual ? 'OK' : 'MISMATCH'}`);
    }
  } else console.log('XMP: MISSING');

  const xiaomi = jpeg.segments.find((s) => s.marker === 'APP4');
  console.log('XIAOMI_CUSTOMIZE APP4:', xiaomi ? 'present' : 'MISSING');

  // Validate MP4 trailer.
  const mp4 = buf.subarray(jpeg.jpegEnd);
  console.log('MP4 brand:', mp4.subarray(8, 12).toString('ascii'), ' size field:', readInt(mp4, 0, 4), ' actual:', mp4.length);
  const boxes = walkBoxes(mp4, 0, mp4.length);
  console.log('MP4 boxes:');
  for (const b of boxes) {
    if (['moov', 'trak', 'mdia', 'minf', 'stbl'].includes(b.type) || b.depth <= 1) {
      console.log('  ' + '  '.repeat(b.depth) + b.type + ' ' + b.size + (b.invalid ? ' INVALID' : ''));
    }
  }
  const hasCo64 = boxes.some((b) => b.type === 'co64');
  const hasMeta = boxes.some((b) => b.type === 'meta');
  console.log('co64 (34-bit offsets):', hasCo64 ? 'yes' : 'NO', ' meta:', hasMeta ? 'yes' : 'NO');
}
