// TypeScript port of MotionPhotoConverter.WriteMotionPhoto / BuildXmp.
// The XMP packet is copied verbatim from the version accepted by WeChat; only Item:Length changes.

const XIAOMI_CUSTOMIZE = new TextEncoder().encode(
  'XIAOMI_CUSTOMIZE\0\u0001\u0001{"9a01":"1","8897":"1","version":"32"}'
);

export function buildXmp(videoLength: number): Uint8Array {
  const packet =
    'http://ns.adobe.com/xap/1.0/\0' +
    '<x:xmpmeta xmlns:x="adobe:ns:meta/" x:xmptk="Adobe XMP Core 5.1.0-jc003">\n' +
    '  <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">\n' +
    '    <rdf:Description rdf:about=""\n' +
    '        xmlns:GCamera="http://ns.google.com/photos/1.0/camera/"\n' +
    '        xmlns:Container="http://ns.google.com/photos/1.0/container/"\n' +
    '        xmlns:Item="http://ns.google.com/photos/1.0/container/item/"\n' +
    '      GCamera:MotionPhoto="1"\n' +
    '      GCamera:MotionPhotoVersion="1"\n' +
    '      GCamera:MotionPhotoPresentationTimestampUs="0">\n' +
    '      <Container:Directory>\n' +
    '        <rdf:Seq>\n' +
    '          <rdf:li rdf:parseType="Resource">\n' +
    '            <Container:Item\n' +
    '              Item:Mime="image/jpeg"\n' +
    '              Item:Semantic="Primary"/>\n' +
    '          </rdf:li>\n' +
    '          <rdf:li rdf:parseType="Resource">\n' +
    '            <Container:Item\n' +
    '              Item:Mime="video/mp4"\n' +
    '              Item:Semantic="MotionPhoto"\n' +
    `              Item:Length="${videoLength}"\n` +
    '              Item:Padding="0"/>\n' +
    '          </rdf:li>\n' +
    '        </rdf:Seq>\n' +
    '      </Container:Directory>\n' +
    '    </rdf:Description>\n' +
    '  </rdf:RDF>\n' +
    '</x:xmpmeta>\n';
  return new TextEncoder().encode(packet);
}

function writeJpegSegment(target: Uint8Array, offset: number, marker: number, data: Uint8Array): number {
  const length = data.length + 2;
  target[offset++] = 0xff;
  target[offset++] = marker;
  target[offset++] = (length >> 8) & 0xff;
  target[offset++] = length & 0xff;
  target.set(data, offset);
  return offset + data.length;
}

/**
 * Combine a JPEG cover and an MP4 clip into one Motion Photo JPEG.
 * Returns the combined bytes and the MP4 length (needed for XMP and for playback extraction).
 */
export function writeMotionPhoto(cover: Uint8Array, clip: Uint8Array): { bytes: Uint8Array; videoLength: number } {
  if (
    cover.length < 4 ||
    cover[0] !== 0xff ||
    cover[1] !== 0xd8 ||
    cover[cover.length - 2] !== 0xff ||
    cover[cover.length - 1] !== 0xd9
  ) {
    throw new Error('覆盖图不是有效的 JPEG。');
  }

  // Keep FFmpeg's JFIF APP0 segment first, when present.
  const insert =
    cover.length >= 6 && cover[2] === 0xff && cover[3] === 0xe0
      ? 4 + ((cover[4] << 8) | cover[5])
      : 2;
  const xmp = buildXmp(clip.length);
  const total = insert + 4 + xmp.length + 4 + XIAOMI_CUSTOMIZE.length + (cover.length - insert) + clip.length;
  const out = new Uint8Array(total);

  let offset = 0;
  out.set(cover.subarray(0, insert), offset);
  offset += insert;
  offset = writeJpegSegment(out, offset, 0xe1, xmp);
  offset = writeJpegSegment(out, offset, 0xe4, XIAOMI_CUSTOMIZE);
  out.set(cover.subarray(insert), offset);
  offset += cover.length - insert;
  out.set(clip, offset);
  return { bytes: out, videoLength: clip.length };
}
