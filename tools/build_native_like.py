#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""
以手机原生实况照片为模板重构对照样本，每次只改一个变量（视频时长 / JPEG 头段序列），
用来定位平台侧的硬性校验条件。详见 README「可验证循环」。

用法:
    python tools/build_native_like.py --native 原生实况.jpg --source 待测输出_MP.jpg --out ./variants

参数:
    --native  手机原生拍摄/系统工具生成的实况照片，作为头段模板与对照基线
    --source  本项目导出的 *_MP.jpg，作为封面与视频来源
    --out     样本输出目录
    --ffmpeg  ffmpeg 可执行文件路径，默认从 PATH 查找
"""
import argparse
import os
import re
import shutil
import struct
import subprocess

NATIVE = ''
SRC = ''
OUT = ''
FFMPEG = ''


def split(d):
    i = d.find(b'ftyp', 4) - 4
    return d[:i], d[i:]


def seglist(d):
    """返回 (marker, start, total_len) 直到 SOS 之前的段；SOS 之后为图像数据"""
    p = 2
    out = []
    while p + 4 <= len(d):
        if d[p] != 0xFF:
            break
        mc = d[p + 1]
        if mc in (0xD8, 0xD9):
            p += 2
            continue
        ln = struct.unpack('>H', d[p + 2:p + 4])[0]
        out.append((mc, p, 2 + ln))
        if mc == 0xDA:
            break
        p += 2 + ln
    return out


def grab(d, marker, pred=None):
    for mc, p, tl in seglist(d):
        if mc == marker:
            payload = d[p + 4:p + tl]
            if pred is None or pred(payload):
                return d[p:p + tl]
    return None


def cover_body(d):
    """从 SOF 之后（DQT 开始）到文件末（含 FFD9），去掉所有 APPn/COM"""
    keep_from = None
    for mc, p, tl in seglist(d):
        if mc in (0xDB, 0xC0, 0xC1, 0xC2, 0xC4, 0xDD, 0xDA):
            keep_from = p
            break
    return d[keep_from:]


def scan_tail(d, start):
    """从 start 起找到 JPEG 数据结束（FFD9），返回结束位置"""
    i = d.find(b'\xff\xd9', start)
    return i + 2


def build_header(native, xmp_video_len):
    """按原生顺序拼头：Exif APP1 → APP4 → XMP APP1 → JFIF APP0 → ICC APP2"""
    exif = grab(native, 0xE1, lambda p: p.startswith(b'Exif'))
    app4 = grab(native, 0xE4)
    xmp  = grab(native, 0xE1, lambda p: p.startswith(b'http://ns.adobe.com'))
    jfif = grab(native, 0xE0)
    icc  = grab(native, 0xE2)

    # 重写 XMP 里的 Item:Length
    xp = xmp[4:]
    head_len = len(b'http://ns.adobe.com/xap/1.0/\x00')
    meta = xp[head_len:]
    meta = re.sub(rb'Item:Length="\d+"', b'Item:Length="%d"' % xmp_video_len, meta)
    xmp = b'\xff\xe1' + struct.pack('>H', head_len + len(meta) + 2) + xp[:head_len] + meta
    return exif + app4 + xmp + jfif + icc


def patch_xmp(cover, video_len):
    """就地改写自带 XMP 的 Item:Length"""
    m = re.search(rb'Item:Length="(\d+)"', cover)
    if not m:
        raise SystemExit('封面里找不到 Item:Length')
    old = m.group(0)
    new = b'Item:Length="%d"' % video_len
    if len(new) != len(old):
        raise SystemExit('长度字段宽度变了，需重算段长')
    return cover[:m.start()] + new + cover[m.end():]


def wrap(src_jpeg, native, video, use_native_header):
    cover, _ = split(src_jpeg)
    if use_native_header:
        body = cover_body(cover)
        body = body[:scan_tail(body, 0)]
        return b'\xff\xd8' + build_header(native, len(video)) + body + video
    return patch_xmp(cover, len(video)) + video


def main():
    os.makedirs(OUT, exist_ok=True)
    nat = open(NATIVE, 'rb').read()
    src = open(SRC, 'rb').read()
    nat_cover, nat_video = split(nat)
    src_cover, src_video = split(src)

    # 3 秒版本（无损截断）
    trim = os.path.join(OUT, '_v3.mp4')
    subprocess.run([FFMPEG, '-v', 'error', '-y', '-i', os.path.join(OUT, '_src.mp4'),
                    '-t', '3', '-c', 'copy', trim], check=True)
    v3 = open(trim, 'rb').read()
    print('视频 3s 长度', len(v3), ' 原始 4s 长度', len(src_video))

    # 3 秒 + 贴近原生码率（Main@4.0 / 30fps / GOP 30 / 44.1k 立体声）
    rec = os.path.join(OUT, '_v3low.mp4')
    subprocess.run([FFMPEG, '-v', 'error', '-y', '-i', os.path.join(OUT, '_src.mp4'),
                    '-t', '3', '-c:v', 'libx264', '-profile:v', 'main', '-level', '4.0',
                    '-b:v', '1600k', '-maxrate', '2000k', '-bufsize', '4000k',
                    '-r', '30', '-g', '30', '-pix_fmt', 'yuv420p',
                    '-c:a', 'aac', '-b:a', '96k', '-ar', '44100', '-ac', '2',
                    rec], check=True)
    v3low = open(rec, 'rb').read()
    print('低码率 3s 长度', len(v3low))

    # X1 对照：原生原样
    open(os.path.join(OUT, 'X1_native_control.jpg'), 'wb').write(nat)

    # X2：3s + 原生头段序列
    open(os.path.join(OUT, 'X2_3s_nativehead.jpg'), 'wb').write(
        wrap(src, nat, v3, True))

    # X3：3s + 现有头（无 Exif、带 Lavc COM）
    open(os.path.join(OUT, 'X3_3s_apphead.jpg'), 'wb').write(
        wrap(src, nat, v3, False))

    # X4：4s + 原生头段序列（隔离时长因素）
    open(os.path.join(OUT, 'X4_4s_nativehead.jpg'), 'wb').write(
        wrap(src, nat, src_video, True))

    # X5：3s + 原生头段序列 + 接近原生码率
    open(os.path.join(OUT, 'X5_3s_lowbitrate.jpg'), 'wb').write(
        wrap(src, nat, v3low, True))

    # X6/X7：找 3.0~4.0 之间的边界
    for tag, sec in (('X6_3p5s_nativehead', '3.5'), ('X7_3p9s_nativehead', '3.9')):
        cut = os.path.join(OUT, '_v' + sec + '.mp4')
        subprocess.run([FFMPEG, '-v', 'error', '-y', '-i', os.path.join(OUT, '_src.mp4'),
                        '-t', sec, '-c', 'copy', cut], check=True)
        body = open(cut, 'rb').read()
        open(os.path.join(OUT, tag + '.jpg'), 'wb').write(wrap(src, nat, body, True))
        print(tag, '视频', len(body))

    for f in sorted(os.listdir(OUT)):
        if f.startswith('X'):
            p = os.path.join(OUT, f)
            print(f, os.path.getsize(p))


def parse_args():
    parser = argparse.ArgumentParser(
        description='以原生实况照片为模板生成单变量对照样本，用于定位平台侧的硬性校验条件。')
    parser.add_argument('--native', required=True, help='原生实况照片（头段模板 + X1 基线）')
    parser.add_argument('--source', required=True, help='本项目导出的 *_MP.jpg')
    parser.add_argument('--out', required=True, help='样本输出目录')
    parser.add_argument('--ffmpeg', help='ffmpeg 路径，默认从 PATH 查找')
    return parser.parse_args()


if __name__ == '__main__':
    args = parse_args()
    ffmpeg = args.ffmpeg or shutil.which('ffmpeg')
    if not ffmpeg:
        raise SystemExit('找不到 ffmpeg，请用 --ffmpeg 指定可执行文件路径。')
    globals().update(NATIVE=args.native, SRC=args.source, OUT=args.out, FFMPEG=ffmpeg)
    for path, label in ((NATIVE, '--native'), (SRC, '--source')):
        if not os.path.isfile(path):
            raise SystemExit('文件不存在: %s %s' % (label, path))
    # 先把内嵌视频落盘
    src = open(SRC, 'rb').read()
    os.makedirs(OUT, exist_ok=True)
    open(os.path.join(OUT, '_src.mp4'), 'wb').write(split(src)[1])
    main()
