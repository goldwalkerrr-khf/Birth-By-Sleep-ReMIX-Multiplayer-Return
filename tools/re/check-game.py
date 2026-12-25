#!/usr/bin/env python3
"""Checks whether a Birth by Sleep exe is the game build MirageNet supports.

    python tools/re/check-game.py "<game folder or exe>" [--deep] [--json] [--show-path]

Reads the exe's PE header (machine, TimeDateStamp, SizeOfImage, CLR header) and the file's size and SHA-256, and
compares them with the supported build in src/Game/Addresses.cs, which it parses, so the values live in one place.
--deep also compares the code bytes MirageNet checks before it hooks or patches anything: the build signatures in
Addresses.cs (the mod's own build check) and the inline function and patch checks in src/Game/*.cs.

Exit codes: 0 the supported build, 2 a different build, 1 not the game exe or an error.

Read-only: it opens the exe for reading and writes nothing. Output names only the exe's file name; --show-path adds
the full path (leave it out of bug reports). Python 3 standard library only; works on Windows and Linux.
"""

import argparse
import datetime
import glob
import hashlib
import json
import os
import re
import struct
import sys

GAME_EXE_NAME = 'KINGDOM HEARTS Birth by Sleep FINAL MIX.exe'

MACHINE_AMD64 = 0x8664
MAGIC_PE32_PLUS = 0x20B
CLR_DIRECTORY = 14

DEFAULT_SOURCE = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

EXIT_SUPPORTED = 0
EXIT_ERROR = 1
EXIT_DIFFERENT = 2


class NotGameExe(Exception):
    """The file isn't an x64 Windows exe with a CLR header, so it can't be the Birth by Sleep exe."""


# ---- The supported build, from the mod's sources ---------------------------------------------------------------

_HEX_BYTES = r'[0-9A-Fa-f]{2}(?: [0-9A-Fa-f]{2})*'


def _hex_bytes(text):
    return bytes(int(b, 16) for b in text.split())


def parse_addresses(text):
    """The build fingerprint and code signatures from the text of Addresses.cs. Raises ValueError if one is
    missing, so a changed file layout fails loudly instead of checking against nothing."""
    stamp = re.search(r'\bPeTimeDateStamp\s*=\s*0x([0-9A-Fa-f]+)\s*;', text)
    size = re.search(r'\bPeSizeOfImage\s*=\s*0x([0-9A-Fa-f]+)\s*;', text)
    block = re.search(r'\bSignatures\s*=\s*\{(.*?)\};', text, re.S)
    if not stamp or not size:
        raise ValueError('PeTimeDateStamp or PeSizeOfImage not found in Addresses.cs')
    if not block:
        raise ValueError('the Signatures array was not found in Addresses.cs')
    signatures = []
    for m in re.finditer(r'new\s+CodeSignature\(\s*0x([0-9A-Fa-f]+)\s*,\s*"(' + _HEX_BYTES + r')"\s*\)', block.group(1)):
        signatures.append({'rva': int(m.group(1), 16), 'bytes': _hex_bytes(m.group(2)), 'source': 'Addresses.cs'})
    if not signatures:
        raise ValueError('no CodeSignature entries found in Addresses.cs')
    return {'time_date_stamp': int(stamp.group(1), 16), 'size_of_image': int(size.group(1), 16),
            'signatures': signatures}


def parse_inline_checks(path, text):
    """Byte checks written inline in a source file: a call taking an RVA followed by the expected bytes, as
    NetLib.Bind(0x..., "48 83 ...") and CodePatch.Install("name", 0x..., Hex("...")) do."""
    checks = []
    name = os.path.basename(path)
    for m in re.finditer(r'0x([0-9A-Fa-f]+)\s*,\s*(?:Hex\(\s*)?"(' + _HEX_BYTES + r')"', text):
        line = text.count('\n', 0, m.start()) + 1
        checks.append({'rva': int(m.group(1), 16), 'bytes': _hex_bytes(m.group(2)), 'source': '%s:%d' % (name, line)})
    return checks + parse_call_lists(name, text)


def parse_call_lists(name, text):
    """Lists of places that must call one function, checked with VerifyCalls(List, RvaFunction): each place holds a
    near call (E8) to it."""
    checks = []
    for use in re.finditer(r'VerifyCalls\((\w+)\s*,\s*(\w+)\)\s*;', text):
        target = re.search(r'\b%s\s*=\s*0x([0-9A-Fa-f]+)' % use.group(2), text)
        block = re.search(r'\bint\[\]\s+%s\s*=\s*\{(.*?)\};' % use.group(1), text, re.S)
        if not target or not block:
            raise ValueError('%s: the list %s or its target %s was not found' % (name, use.group(1), use.group(2)))
        for m in re.finditer(r'0x([0-9A-Fa-f]+)', re.sub(r'//[^\n]*', lambda c: ' ' * len(c.group()), block.group(1))):
            rva = int(m.group(1), 16)
            line = text.count('\n', 0, block.start(1) + m.start()) + 1
            call = b'\xE8' + struct.pack('<i', int(target.group(1), 16) - (rva + 5))
            checks.append({'rva': rva, 'bytes': call, 'source': '%s:%d' % (name, line)})
    return checks


def load_supported(source):
    """Reads the supported build from a MirageNet source tree (the folder holding src/)."""
    game_dir = os.path.join(source, 'src', 'Game')
    with open(os.path.join(game_dir, 'Addresses.cs'), encoding='utf-8') as f:
        facts = parse_addresses(f.read())
    inline = []
    for path in sorted(glob.glob(os.path.join(game_dir, '*.cs'))):
        if os.path.basename(path) == 'Addresses.cs':
            continue
        with open(path, encoding='utf-8') as f:
            inline.extend(parse_inline_checks(path, f.read()))
    facts['inline_checks'] = inline
    return facts


# ---- The exe ---------------------------------------------------------------------------------------------------

def _read_at(f, offset, count, what):
    f.seek(offset)
    data = f.read(count)
    if len(data) != count:
        raise NotGameExe('the file is truncated (it ends inside the %s)' % what)
    return data


def read_pe(f):
    """Facts from the PE header of an open file. Raises NotGameExe for anything that isn't an x64 PE32+ image."""
    head = f.read(0x40)
    if len(head) < 2 or head[:2] != b'MZ':
        raise NotGameExe('not a Windows executable (no MZ header)')
    if len(head) < 0x40:
        raise NotGameExe('the file is truncated (it ends inside the MZ header)')
    pe = struct.unpack_from('<I', head, 0x3C)[0]
    if pe < 0x40 or pe > 0x10000:
        raise NotGameExe('not a Windows executable (bad PE header offset)')
    coff = _read_at(f, pe, 24, 'PE header')
    if coff[:4] != b'PE\0\0':
        raise NotGameExe('not a Windows executable (no PE signature)')
    machine, sections, stamp, _, _, opt_size, _ = struct.unpack_from('<HHIIIHH', coff, 4)
    opt = _read_at(f, pe + 24, opt_size, 'optional header') if opt_size >= 2 else b''
    magic = struct.unpack_from('<H', opt, 0)[0] if opt else 0
    facts = {'machine': machine, 'magic': magic, 'time_date_stamp': stamp}
    if machine != MACHINE_AMD64 or magic != MAGIC_PE32_PLUS:
        raise NotGameExe('not a 64-bit (x64) Windows executable (machine 0x%04X, optional header magic 0x%X); '
                         'the Birth by Sleep exe is one' % (machine, magic))
    if opt_size < 112:
        raise NotGameExe('the file is truncated (the optional header is too short)')
    facts['size_of_image'] = struct.unpack_from('<I', opt, 56)[0]
    dirs = struct.unpack_from('<I', opt, 108)[0]
    clr_rva, clr_size = 0, 0
    if dirs > CLR_DIRECTORY and opt_size >= 112 + (CLR_DIRECTORY + 1) * 8:
        clr_rva, clr_size = struct.unpack_from('<II', opt, 112 + CLR_DIRECTORY * 8)
    facts['clr_header'] = clr_rva != 0 and clr_size != 0
    table = _read_at(f, pe + 24 + opt_size, sections * 40, 'section table')
    facts['sections'] = []
    for i in range(sections):
        vsize, va, raw_size, raw_ptr = struct.unpack_from('<IIII', table, i * 40 + 8)
        facts['sections'].append((va, max(vsize, raw_size), raw_size, raw_ptr))
    return facts


def read_code(f, sections, rva, count):
    """count bytes at an RVA from the file, or None if that range isn't backed by file data."""
    for va, vsize, raw_size, raw_ptr in sections:
        if va <= rva and rva + count <= va + vsize:
            if rva - va + count > raw_size:
                return None
            f.seek(raw_ptr + rva - va)
            data = f.read(count)
            return data if len(data) == count else None
    return None


def file_digest(f):
    f.seek(0)
    h = hashlib.sha256()
    size = 0
    while True:
        chunk = f.read(1 << 20)
        if not chunk:
            break
        h.update(chunk)
        size += len(chunk)
    return size, h.hexdigest()


# ---- The check -------------------------------------------------------------------------------------------------

def find_exe(path):
    if os.path.isdir(path):
        exe = os.path.join(path, GAME_EXE_NAME)
        if not os.path.isfile(exe):
            raise IOError("the folder does not hold '%s'" % GAME_EXE_NAME)
        return exe
    if not os.path.isfile(path):
        raise IOError('no such file or folder')
    return path


def check(path, supported, deep=False):
    """The result of checking one exe, as a dict (the --json output)."""
    exe = find_exe(path)
    result = {'file': os.path.basename(exe), 'path': os.path.abspath(exe), 'deep': deep}
    expected = {'time_date_stamp': '0x%08X' % supported['time_date_stamp'],
                'size_of_image': '0x%08X' % supported['size_of_image']}
    result['supported_build'] = expected
    with open(exe, 'rb') as f:
        result['file_size'], result['sha256'] = file_digest(f)
        f.seek(0)
        try:
            pe = read_pe(f)
        except NotGameExe as e:
            result['verdict'] = 'not-game-exe'
            result['reason'] = str(e)
            return result
        result['machine'] = '0x%04X' % pe['machine']
        result['time_date_stamp'] = '0x%08X' % pe['time_date_stamp']
        result['size_of_image'] = '0x%08X' % pe['size_of_image']
        result['clr_header'] = pe['clr_header']
        if not pe['clr_header']:
            result['verdict'] = 'not-game-exe'
            result['reason'] = ('no CLR header: the Birth by Sleep exe is a mixed native/.NET image, and MirageNet '
                                'loads through its .NET runtime')
            return result
        differences = []
        for field, key in (('TimeDateStamp', 'time_date_stamp'), ('SizeOfImage', 'size_of_image')):
            if pe[key] != supported[key]:
                differences.append({'field': field, 'found': result[key], 'supported': expected[key]})
        if deep:
            checks = []
            for sig in supported['signatures'] + supported['inline_checks']:
                found = read_code(f, pe['sections'], sig['rva'], len(sig['bytes']))
                entry = {'rva': '0x%X' % sig['rva'], 'source': sig['source'], 'match': found == sig['bytes']}
                if found is None:
                    entry['detail'] = 'not in the file'
                elif found != sig['bytes']:
                    entry['detail'] = 'byte %d differs' % next(i for i in range(len(found)) if found[i] != sig['bytes'][i])
                checks.append(entry)
            result['code_checks'] = checks
            bad = [c for c in checks if not c['match']]
            if bad:
                differences.append({'field': 'code', 'found': '%d of %d byte checks differ' % (len(bad), len(checks)),
                                    'supported': 'all match'})
    result['differences'] = differences
    result['verdict'] = 'different' if differences else 'supported'
    return result


def _linked(stamp_hex):
    try:
        t = datetime.datetime(1970, 1, 1) + datetime.timedelta(seconds=int(stamp_hex, 16))
        return ' (linked %s UTC)' % t.strftime('%Y-%m-%d %H:%M')
    except (ValueError, OverflowError):
        return ''


def format_text(r, show_path):
    lines = ['MirageNet game check: ' + r['file']]
    if show_path:
        lines.append('  path           ' + r['path'])
    lines.append('  file size      {:,} bytes'.format(r['file_size']))
    lines.append('  SHA-256        ' + r['sha256'])
    if 'machine' in r:
        lines.append('  machine        ' + r['machine'] + (' (x64)' if r['machine'] == '0x8664' else ''))
        lines.append('  TimeDateStamp  ' + r['time_date_stamp'] + _linked(r['time_date_stamp']))
        lines.append('  SizeOfImage    ' + r['size_of_image'])
        lines.append('  CLR header     ' + ('present' if r['clr_header'] else 'absent'))
    for c in r.get('code_checks', []):
        lines.append('  code %-9s %s  (%s)' % (c['rva'], 'matches' if c['match'] else 'DIFFERS: ' + c['detail'],
                                              c['source']))
    sb = r['supported_build']
    if r['verdict'] == 'supported':
        lines.append('Verdict: supported. This is the build MirageNet supports (TimeDateStamp %s, SizeOfImage %s%s).'
                     % (sb['time_date_stamp'], sb['size_of_image'],
                        ', code checks match' if r['deep'] else ''))
    elif r['verdict'] == 'different':
        lines.append('Verdict: a different build. MirageNet supports TimeDateStamp %s, SizeOfImage %s; this exe '
                     'differs in:' % (sb['time_date_stamp'], sb['size_of_image']))
        for d in r['differences']:
            lines.append('  - %s: %s (supported: %s)' % (d['field'], d['found'], d['supported']))
        lines.append('The game was probably updated. MirageNet stays passive on this exe until it gets addresses '
                     'for it; see docs/GAME-UPDATES.md.')
    else:
        lines.append('Verdict: not the game exe: ' + r['reason'] + '.')
    return '\n'.join(lines) + '\n'


def main(argv=None, out=None):
    out = out or sys.stdout
    parser = argparse.ArgumentParser(
        description='Checks whether a Birth by Sleep exe is the game build MirageNet supports (read-only).')
    parser.add_argument('target', help='the game folder, or the exe itself')
    parser.add_argument('--deep', action='store_true', help='also compare the code bytes MirageNet checks')
    parser.add_argument('--json', action='store_true', help='print the result as JSON')
    parser.add_argument('--show-path', action='store_true', help='print the full path (keep it out of bug reports)')
    parser.add_argument('--source', default=DEFAULT_SOURCE,
                        help='MirageNet source tree to read src/Game/Addresses.cs from (default: this checkout)')
    args = parser.parse_args(argv)

    def fail(message):
        if args.json:
            out.write(json.dumps({'verdict': 'error', 'error': message}, indent=2) + '\n')
        else:
            out.write('Error: ' + message + '\n')
        return EXIT_ERROR

    try:
        supported = load_supported(args.source)
    except (IOError, OSError, ValueError) as e:
        return fail('could not read the supported build from src/Game/Addresses.cs: ' +
                    (e.strerror if isinstance(e, EnvironmentError) and e.strerror else str(e)))
    name = os.path.basename(os.path.normpath(args.target)) or args.target
    try:
        result = check(args.target, supported, args.deep)
    except (IOError, OSError) as e:
        where = args.target if args.show_path else name
        return fail('%s: %s' % (where, e.strerror if getattr(e, 'strerror', None) else str(e)))
    if not args.show_path:
        del result['path']
    if args.json:
        out.write(json.dumps(result, indent=2) + '\n')
    else:
        out.write(format_text(result, args.show_path))
    if result['verdict'] == 'supported':
        return EXIT_SUPPORTED
    if result['verdict'] == 'different':
        return EXIT_DIFFERENT
    return EXIT_ERROR


if __name__ == '__main__':
    sys.exit(main())
