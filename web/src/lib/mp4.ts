// Byte-for-byte TypeScript port of MotionPhotoMp4.cs.
// Repacks FFmpeg's non-fragmented MP4 into the chunk layout used by Android Motion Photos.
// Keeping this identical to the C# version is critical: WeChat parses the MP4 at save time.

interface Box {
  type: string;
  data?: Uint8Array;
  children?: Box[];
}

function asciiBytes(text: string): Uint8Array {
  const out = new Uint8Array(text.length);
  for (let i = 0; i < text.length; i++) out[i] = text.charCodeAt(i) & 0xff;
  return out;
}

function asciiOf(bytes: Uint8Array): string {
  let out = '';
  for (let i = 0; i < bytes.length; i++) out += String.fromCharCode(bytes[i]);
  return out;
}

function readInt(data: Uint8Array, offset: number, length: number): number {
  let result = 0;
  for (let i = 0; i < length; i++) result = result * 256 + data[offset + i];
  return result;
}

function writeIntTo(data: Uint8Array, offset: number, value: number, length: number): void {
  for (let shift = (length - 1) * 8; shift >= 0; shift -= 8) {
    data[offset++] = Math.floor(value / Math.pow(2, shift)) % 256;
  }
}

class ByteReader {
  readonly data: Uint8Array;
  pos: number;
  constructor(data: Uint8Array, pos = 0) {
    this.data = data;
    this.pos = pos;
  }
  get length(): number {
    return this.data.length;
  }
  readBytes(count: number): Uint8Array {
    if (count < 0 || this.pos + count > this.data.length) throw new Error('MP4 读取越界');
    const out = this.data.subarray(this.pos, this.pos + count);
    this.pos += count;
    return out;
  }
  readInt(length: number): number {
    const value = readInt(this.data, this.pos, length);
    this.pos += length;
    return value;
  }
  readType(): string {
    return asciiOf(this.readBytes(4));
  }
}

class ByteWriter {
  private buffer = new Uint8Array(1024 * 1024);
  private len = 0;
  private ensure(extra: number): void {
    if (this.len + extra <= this.buffer.length) return;
    let capacity = this.buffer.length * 2;
    while (capacity < this.len + extra) capacity *= 2;
    const grown = new Uint8Array(capacity);
    grown.set(this.buffer.subarray(0, this.len));
    this.buffer = grown;
  }
  get position(): number {
    return this.len;
  }
  writeByte(value: number): void {
    this.ensure(1);
    this.buffer[this.len++] = value & 0xff;
  }
  writeBytes(data: Uint8Array): void {
    this.ensure(data.length);
    this.buffer.set(data, this.len);
    this.len += data.length;
  }
  writeInt(value: number, length: number): void {
    if (length < 1 || length > 8) throw new Error('invalid integer length');
    this.ensure(length);
    for (let shift = (length - 1) * 8; shift >= 0; shift -= 8) {
      this.buffer[this.len++] = Math.floor(value / Math.pow(2, shift)) % 256;
    }
  }
  writeAt(position: number, value: number, length: number): void {
    writeIntTo(this.buffer, position, value, length);
  }
  writeType(type: string): void {
    this.writeBytes(asciiBytes(type));
  }
  toUint8Array(): Uint8Array {
    return this.buffer.slice(0, this.len);
  }
}

function boxSize(box: Box): number {
  return 8 + (box.children ? box.children.reduce((sum, child) => sum + boxSize(child), 0) : box.data!.length);
}

function writeBox(writer: ByteWriter, box: Box): void {
  writer.writeInt(boxSize(box), 4);
  writer.writeType(box.type);
  if (box.children) {
    for (const child of box.children) writeBox(writer, child);
  } else {
    writer.writeBytes(box.data!);
  }
}

function getBox(box: Box, type: string): Box {
  const found = box.children!.find((child) => child.type === type);
  if (!found) throw new Error(`MP4 缺少 ${type} 盒子`);
  return found;
}

function readHeaderTyped(reader: ByteReader): { size: number; type: string } {
  let size = reader.readInt(4);
  const type = reader.readType();
  let header = 8;
  if (size === 1) {
    size = reader.readInt(8);
    header = 16;
  }
  if (size === 0) return { size: reader.length - reader.pos, type };
  if (size < header || size - header > reader.length - reader.pos) throw new Error('MP4 盒子长度无效。');
  return { size: size - header, type };
}

function readTree(reader: ByteReader, type: string, end: number): Box {
  if (type === 'moov' || type === 'trak' || type === 'mdia' || type === 'minf' || type === 'stbl') {
    const children: Box[] = [];
    while (reader.pos < end) {
      const { size, type: childType } = readHeaderTyped(reader);
      if (size > end - reader.pos) throw new Error('MP4 索引超出盒子边界。');
      children.push(readTree(reader, childType, reader.pos + size));
    }
    return { type, children };
  }
  return { type, data: reader.readBytes(end - reader.pos) };
}

function readMovie(reader: ByteReader): Box {
  while (reader.pos < reader.length) {
    const { size, type } = readHeaderTyped(reader);
    const end = reader.pos + size;
    if (type === 'moov') return readTree(reader, type, end);
    reader.pos = end;
  }
  throw new Error('MP4 缺少影片索引。');
}

function writeMovieDates(header: Uint8Array): void {
  // ISO BMFF stores movie dates as seconds since 1904-01-01 UTC.
  const width = header[0] === 0 ? 4 : 8;
  const now = Math.floor((Date.now() - Date.UTC(1904, 0, 1)) / 1000);
  if (width === 4 && now > 0xffffffff) return;
  for (let offset = 4; offset <= 4 + width; offset += width) {
    if (readInt(header, offset, width) !== 0) continue;
    writeIntTo(header, offset, now, width);
  }
}

function buildPayload(write: (writer: ByteWriter) => void): Uint8Array {
  const writer = new ByteWriter();
  write(writer);
  return writer.toUint8Array();
}

function metadataItem(index: number, type: number, value: Uint8Array): Box {
  const data: Box = {
    type: 'data',
    data: buildPayload((writer) => {
      writer.writeInt(type, 4);
      writer.writeInt(0, 4);
      writer.writeBytes(value);
    }),
  };
  return { type: '\0\0\0' + String.fromCharCode(index), children: [data] };
}

function createMotionPhotoMetadata(): Box {
  // Movie-level compatibility tags shared by the reference files accepted by WeChat.
  const handler: Box = {
    type: 'hdlr',
    data: buildPayload((writer) => {
      writer.writeInt(0, 8);
      writer.writeType('mdta');
      writer.writeInt(0, 8);
      writer.writeInt(0, 5);
    }),
  };
  const keys: Box = {
    type: 'keys',
    data: buildPayload((writer) => {
      writer.writeInt(0, 4);
      writer.writeInt(2, 4);
      writeBox(writer, { type: 'mdta', data: asciiBytes('com.android.version') });
      writeBox(writer, { type: 'mdta', data: asciiBytes('com.video.file.type') });
    }),
  };
  const ilst: Box = {
    type: 'ilst',
    children: [
      metadataItem(1, 1, asciiBytes('16')),
      metadataItem(2, 67, new Uint8Array(4)),
    ],
  };
  return { type: 'meta', children: [handler, keys, ilst] };
}

function isIdentityVideoEdit(box: Box, track: Box): boolean {
  if (box.type !== 'edts' || box.data!.length !== 28) return false;
  const edit = box.data!;
  const header = getBox(track, 'tkhd').data!;
  return (
    header[0] === 0 &&
    readInt(edit, 4, 4) === 0x656c7374 &&
    readInt(edit, 8, 4) === 0 &&
    readInt(edit, 12, 4) === 1 &&
    readInt(edit, 16, 4) === readInt(header, 20, 4) &&
    readInt(edit, 20, 4) === 0 &&
    readInt(edit, 24, 4) === 0x10000
  );
}

class Track {
  private sampleTable: Box;
  private sizes: number[];
  private positions: number[];
  private decodeTimes: number[];
  private timescale: number;
  private offsets: number[] = [];
  private counts: number[] = [];
  private next = 0;
  readonly kind: string;

  constructor(trackBox: Box) {
    const media = getBox(trackBox, 'mdia');
    const handler = getBox(media, 'hdlr').data!;
    this.kind = asciiOf(handler.subarray(8, 12));
    const clock = getBox(media, 'mdhd').data!;
    this.timescale = readInt(clock, clock[0] === 0 ? 12 : 20, 4);
    if (this.timescale <= 0) throw new Error('MP4 轨道时间单位无效。');
    this.sampleTable = getBox(getBox(media, 'minf'), 'stbl');
    const sizeTable = getBox(this.sampleTable, 'stsz').data!;
    const fixedSize = readInt(sizeTable, 4, 4);
    const count = readInt(sizeTable, 8, 4);
    this.sizes = new Array(count);
    for (let i = 0; i < count; i++) {
      this.sizes[i] = fixedSize > 0 ? fixedSize : readInt(sizeTable, 12 + i * 4, 4);
    }
    this.positions = this.readPositions();
    this.decodeTimes = this.readDecodeTimes();
    if (this.kind === 'vide') {
      trackBox.children = trackBox.children!.filter((box) => !isIdentityVideoEdit(box, trackBox));
    }
  }

  get hasSamples(): boolean {
    return this.next < this.sizes.length;
  }

  private readPositions(): number[] {
    const map = getBox(this.sampleTable, 'stsc').data!;
    const table = this.sampleTable.children!.find((box) => box.type === 'stco' || box.type === 'co64')!;
    const width = table.type === 'co64' ? 8 : 4;
    const chunkCount = readInt(table.data!, 4, 4);
    const mapCount = readInt(map, 4, 4);
    const result = new Array<number>(this.sizes.length);
    let index = 0;
    let row = 0;
    for (let chunk = 1; chunk <= chunkCount; chunk++) {
      while (row + 1 < mapCount && readInt(map, 8 + (row + 1) * 12, 4) <= chunk) row++;
      if (readInt(map, 16 + row * 12, 4) !== 1) throw new Error('MP4 使用了多种样本描述。');
      let position = readInt(table.data!, 8 + (chunk - 1) * width, width);
      const samples = readInt(map, 12 + row * 12, 4);
      for (let i = 0; i < samples; i++, index++) {
        result[index] = position;
        position += this.sizes[index];
      }
    }
    if (index !== this.sizes.length) throw new Error('MP4 样本位置表不完整。');
    return result;
  }

  private readDecodeTimes(): number[] {
    const table = getBox(this.sampleTable, 'stts').data!;
    const result = new Array<number>(this.sizes.length);
    let time = 0;
    let index = 0;
    const rows = readInt(table, 4, 4);
    for (let row = 0; row < rows; row++) {
      const count = readInt(table, 8 + row * 8, 4);
      const duration = readInt(table, 12 + row * 8, 4);
      for (let i = 0; i < count; i++, index++) {
        result[index] = time;
        time += duration;
      }
    }
    if (index !== this.sizes.length) throw new Error('MP4 样本时间表不完整。');
    return result;
  }

  copyChunk(second: number, input: Uint8Array, output: ByteWriter): void {
    const first = this.next;
    const offset = output.position;
    const end = second * this.timescale;
    while (this.hasSamples && this.decodeTimes[this.next] < end) {
      const remaining = this.sizes[this.next];
      const position = this.positions[this.next];
      if (position < 0 || position > input.length - remaining) throw new Error('MP4 样本位置无效。');
      output.writeBytes(input.subarray(position, position + remaining));
      this.next++;
    }
    if (this.next > first) {
      this.offsets.push(offset);
      this.counts.push(this.next - first);
    }
  }

  finish(): void {
    const stsc = buildPayload((writer) => {
      const rows: number[] = [];
      for (let i = 0; i < this.counts.length; i++) {
        if (i === 0 || this.counts[i] !== this.counts[i - 1]) rows.push(i);
      }
      writer.writeInt(0, 4);
      writer.writeInt(rows.length, 4);
      for (const row of rows) {
        writer.writeInt(row + 1, 4);
        writer.writeInt(this.counts[row], 4);
        writer.writeInt(1, 4);
      }
    });
    getBox(this.sampleTable, 'stsc').data = stsc;

    const index = this.sampleTable.children!.find((box) => box.type === 'stco' || box.type === 'co64')!;
    index.type = 'co64';
    index.data = buildPayload((writer) => {
      writer.writeInt(0, 4);
      writer.writeInt(this.offsets.length, 4);
      for (const offset of this.offsets) writer.writeInt(offset, 8);
    });
  }
}

export function repackMp4(input: Uint8Array): Uint8Array {
  const movie = readMovie(new ByteReader(input));
  let tracks = movie.children!.filter((box) => box.type === 'trak').map((box) => new Track(box));
  if (
    tracks.filter((track) => track.kind === 'vide').length !== 1 ||
    tracks.length > 2 ||
    tracks.some((track) => track.kind !== 'vide' && track.kind !== 'soun')
  ) {
    throw new Error('无法封装此动态照片的视频和音频轨道。');
  }
  tracks.sort((a, b) => (a.kind === 'soun' ? 0 : 1) - (b.kind === 'soun' ? 0 : 1));

  const output = new ByteWriter();
  writeBox(output, { type: 'ftyp', data: asciiBytes('mp42\0\0\0\0isommp42') });
  const mediaStart = output.position;
  output.writeInt(1, 4);
  output.writeType('mdat');
  output.writeInt(0, 8);
  for (let second = 1; tracks.some((track) => track.hasSamples); second++) {
    for (const track of tracks) track.copyChunk(second, input, output);
  }
  const mediaEnd = output.position;
  output.writeAt(mediaStart + 8, mediaEnd - mediaStart, 8);
  for (const track of tracks) track.finish();

  movie.children = movie.children!.filter((box) => box.type !== 'udta');
  writeMovieDates(getBox(movie, 'mvhd').data!);
  if (!movie.children!.some((box) => box.type === 'meta')) {
    const mvhdIndex = movie.children!.findIndex((box) => box.type === 'mvhd');
    movie.children!.splice(mvhdIndex + 1, 0, createMotionPhotoMetadata());
  }
  writeBox(output, movie);
  return output.toUint8Array();
}
