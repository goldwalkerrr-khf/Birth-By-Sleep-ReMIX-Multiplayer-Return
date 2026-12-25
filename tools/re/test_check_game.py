"""Tests for tools/re/check-game.py, on synthetic PE files only (no game files).

Run from the repository root with Python 3 (standard library only):

    python tools/re/test_check_game.py

Each test builds small fake executables in a temporary folder: a PE header with the supported (or a wrong)
TimeDateStamp and SizeOfImage, a CLR directory entry, and for the --deep tests a section holding the byte signatures
read from the mod's own sources. The supported values are always read from src/Game/Addresses.cs, never typed here.
"""

import importlib.util
import io
import json
import os
import re
import struct
import subprocess
import sys
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(os.path.dirname(HERE))
TOOL = os.path.join(HERE, 'check-game.py')


def load_tool():
    spec = importlib.util.spec_from_file_location('check_game', TOOL)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


cg = load_tool()

PE_OFFSET = 0x80
OPT_OFFSET = PE_OFFSET + 24
SECTION_TABLE = OPT_OFFSET + 0xF0
TEXT_RVA = 0x1000
TEXT_RAW = 0x400


def make_pe(stamp, size_of_image, clr=True, machine=0x8664, magic=0x20B, patches=None, text_size=0x200):
    """Bytes of a minimal PE image: MZ stub, PE header, a PE32+ optional header with 16 data directories and one
    .text section (RVA 0x1000, file offset 0x400). patches maps an RVA inside .text to the bytes written there."""
    data = bytearray(TEXT_RAW + text_size)
    data[0:2] = b'MZ'
    struct.pack_into('<I', data, 0x3C, PE_OFFSET)
    data[PE_OFFSET:PE_OFFSET + 4] = b'PE\0\0'
    # COFF header: machine, one section, timestamp, no symbols, optional header size, characteristics.
    struct.pack_into('<HHIIIHH', data, PE_OFFSET + 4, machine, 1, stamp, 0, 0, 0xF0, 0x22)
    struct.pack_into('<H', data, OPT_OFFSET, magic)
    struct.pack_into('<I', data, OPT_OFFSET + 56, size_of_image)
    struct.pack_into('<I', data, OPT_OFFSET + 108, 16)                   # NumberOfRvaAndSizes
    if clr:
        struct.pack_into('<II', data, OPT_OFFSET + 112 + 14 * 8, TEXT_RVA, 0x48)
    struct.pack_into('<8sIIII', data, SECTION_TABLE, b'.text', text_size, TEXT_RVA, text_size, TEXT_RAW)
    for rva, raw in (patches or {}).items():
        off = TEXT_RAW + rva - TEXT_RVA
        data[off:off + len(raw)] = raw
    return bytes(data)


def all_signatures():
    """Every byte check --deep makes: the build-gate signatures plus the inline function and patch checks."""
    facts = cg.load_supported(REPO)
    return facts['signatures'] + facts['inline_checks']


def make_deep_pe(stamp, size_of_image, skip_byte_of=None):
    sigs = all_signatures()
    end = max(s['rva'] + len(s['bytes']) for s in sigs)
    patches = {}
    for s in sigs:
        raw = bytearray(s['bytes'])
        if skip_byte_of is not None and s['rva'] == skip_byte_of:
            raw[0] ^= 0xFF
        patches[s['rva']] = bytes(raw)
    return make_pe(stamp, size_of_image, patches=patches, text_size=end - TEXT_RVA + 0x10)


def run(args):
    out = io.StringIO()
    code = cg.main(args, out=out)
    return code, out.getvalue()


class CheckGameTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(prefix='check-game-test-')
        self.dir = self.tmp.name
        facts = cg.load_supported(REPO)
        self.stamp = facts['time_date_stamp']
        self.size = facts['size_of_image']

    def tearDown(self):
        self.tmp.cleanup()

    def write(self, data, name=None):
        path = os.path.join(self.dir, name or cg.GAME_EXE_NAME)
        with open(path, 'wb') as f:
            f.write(data)
        return path

    # ---- verdicts ----------------------------------------------------------------------------------------------

    def test_supported_build(self):
        path = self.write(make_pe(self.stamp, self.size))
        code, out = run([path])
        self.assertEqual(code, 0, out)
        self.assertIn('Verdict: supported', out)
        self.assertIn('0x%08X' % self.stamp, out)

    def test_supported_build_from_the_game_folder(self):
        self.write(make_pe(self.stamp, self.size))
        code, out = run([self.dir])
        self.assertEqual(code, 0, out)
        self.assertIn(cg.GAME_EXE_NAME, out)

    def test_different_stamp(self):
        path = self.write(make_pe(self.stamp + 1, self.size))
        code, out = run([path])
        self.assertEqual(code, 2, out)
        self.assertIn('Verdict: a different build', out)
        self.assertIn('TimeDateStamp', out)
        self.assertIn('0x%08X' % (self.stamp + 1), out)
        self.assertNotIn('SizeOfImage:', out)   # only what differs is listed

    def test_different_size(self):
        path = self.write(make_pe(self.stamp, self.size + 0x1000))
        code, out = run([path, '--json'])
        self.assertEqual(code, 2, out)
        result = json.loads(out)
        self.assertEqual(result['verdict'], 'different')
        self.assertEqual([d['field'] for d in result['differences']], ['SizeOfImage'])

    def test_not_a_pe_file(self):
        path = self.write(b'This is a text file, not a Windows program.\n' * 4)
        code, out = run([path])
        self.assertEqual(code, 1, out)
        self.assertIn('Verdict: not the game exe', out)

    def test_truncated_file(self):
        path = self.write(make_pe(self.stamp, self.size)[:PE_OFFSET + 30])
        code, out = run([path, '--json'])
        self.assertEqual(code, 1, out)
        result = json.loads(out)
        self.assertEqual(result['verdict'], 'not-game-exe')
        self.assertIn('truncated', result['reason'])

    def test_pe_without_clr_header(self):
        path = self.write(make_pe(self.stamp, self.size, clr=False))
        code, out = run([path, '--json'])
        self.assertEqual(code, 1, out)
        result = json.loads(out)
        self.assertEqual(result['verdict'], 'not-game-exe')
        self.assertFalse(result['clr_header'])
        self.assertIn('CLR', result['reason'])

    def test_32_bit_pe(self):
        path = self.write(make_pe(self.stamp, self.size, machine=0x14C, magic=0x10B))
        code, out = run([path])
        self.assertEqual(code, 1, out)
        self.assertIn('not the game exe', out)

    def test_missing_file_and_folder_without_exe(self):
        code, out = run([os.path.join(self.dir, 'nothing-here.exe')])
        self.assertEqual(code, 1, out)
        self.assertIn('Error', out)
        code, out = run([self.dir])
        self.assertEqual(code, 1, out)
        self.assertIn(cg.GAME_EXE_NAME, out)

    def test_json_facts(self):
        data = make_pe(self.stamp, self.size)
        path = self.write(data)
        code, out = run([path, '--json'])
        self.assertEqual(code, 0, out)
        result = json.loads(out)
        self.assertEqual(result['verdict'], 'supported')
        self.assertEqual(result['file'], cg.GAME_EXE_NAME)
        self.assertEqual(result['file_size'], len(data))
        import hashlib
        self.assertEqual(result['sha256'], hashlib.sha256(data).hexdigest())
        self.assertEqual(result['machine'], '0x8664')
        self.assertEqual(result['time_date_stamp'], '0x%08X' % self.stamp)
        self.assertEqual(result['size_of_image'], '0x%08X' % self.size)
        self.assertTrue(result['clr_header'])
        self.assertEqual(result['differences'], [])

    # ---- privacy and read-only ---------------------------------------------------------------------------------

    def test_full_path_only_with_show_path(self):
        path = self.write(make_pe(self.stamp + 1, self.size))
        for args in ([path], [path, '--json'], [path, '--deep'], [os.path.join(self.dir, 'missing.exe')]):
            code, out = run(args)
            self.assertNotIn(self.dir, out, args)
        code, out = run([path, '--show-path'])
        self.assertIn(self.dir, out)
        code, out = run([path, '--show-path', '--json'])
        self.assertEqual(json.loads(out)['path'], os.path.abspath(path))

    def test_writes_nothing(self):
        path = self.write(make_pe(self.stamp, self.size))
        before = sorted(os.listdir(self.dir))
        with open(path, 'rb') as f:
            content = f.read()
        run([path, '--deep'])
        self.assertEqual(sorted(os.listdir(self.dir)), before)
        with open(path, 'rb') as f:
            self.assertEqual(f.read(), content)

    # ---- --deep ------------------------------------------------------------------------------------------------

    def test_deep_all_signatures_match(self):
        path = self.write(make_deep_pe(self.stamp, self.size))
        code, out = run([path, '--deep', '--json'])
        self.assertEqual(code, 0, out)
        result = json.loads(out)
        self.assertEqual(result['verdict'], 'supported')
        self.assertTrue(result['deep'])
        self.assertTrue(all(c['match'] for c in result['code_checks']))
        self.assertEqual(len(result['code_checks']), len(all_signatures()))

    def test_deep_signature_mismatch_is_a_different_build(self):
        gate = cg.load_supported(REPO)['signatures'][0]['rva']
        path = self.write(make_deep_pe(self.stamp, self.size, skip_byte_of=gate))
        code, out = run([path, '--deep'])
        self.assertEqual(code, 2, out)
        self.assertIn('0x%X' % gate, out)
        self.assertIn('Verdict: a different build', out)

    def test_deep_code_outside_the_file(self):
        path = self.write(make_pe(self.stamp, self.size))   # .text is only 0x200 bytes long
        code, out = run([path, '--deep', '--json'])
        self.assertEqual(code, 2, out)
        result = json.loads(out)
        self.assertTrue(all(not c['match'] for c in result['code_checks']))

    def test_without_deep_no_code_checks(self):
        path = self.write(make_pe(self.stamp, self.size))
        code, out = run([path, '--json'])
        result = json.loads(out)
        self.assertFalse(result['deep'])
        self.assertNotIn('code_checks', result)

    def test_command_line_exit_codes(self):
        good = self.write(make_pe(self.stamp, self.size))
        other = self.write(make_pe(self.stamp + 1, self.size), 'other.exe')
        text = self.write(b'not a program', 'notes.txt')
        for path, want in ((good, 0), (other, 2), (text, 1)):
            p = subprocess.run([sys.executable, '-I', TOOL, path], stdout=subprocess.PIPE, stderr=subprocess.PIPE)
            self.assertEqual(p.returncode, want, p.stdout + p.stderr)


class AddressesParserTests(unittest.TestCase):
    SAMPLE = '''
        public const uint PeTimeDateStamp = 0x12345678;
        public const uint PeSizeOfImage = 0x00ABC000;
        public static readonly CodeSignature[] Signatures =
        {
            // a comment
            new CodeSignature(0x1000, "48 83 EC 28"),
            new CodeSignature(0x2A0, "C3"),
        };
        public static readonly VtableInfo[] ResearchVtables = { new VtableInfo("X", 0x10, new long[] { 0x20 }) };
    '''

    def test_sample_parses_exactly(self):
        facts = cg.parse_addresses(self.SAMPLE)
        self.assertEqual(facts['time_date_stamp'], 0x12345678)
        self.assertEqual(facts['size_of_image'], 0xABC000)
        self.assertEqual([(s['rva'], s['bytes']) for s in facts['signatures']],
                         [(0x1000, b'\x48\x83\xEC\x28'), (0x2A0, b'\xC3')])

    def test_missing_constant_is_an_error(self):
        with self.assertRaises(ValueError):
            cg.parse_addresses(self.SAMPLE.replace('PeSizeOfImage', 'SomethingElse'))
        with self.assertRaises(ValueError):
            cg.parse_addresses(self.SAMPLE.replace('Signatures', 'Other'))

    def test_real_addresses_file(self):
        facts = cg.load_supported(REPO)
        with open(os.path.join(REPO, 'src', 'Game', 'Addresses.cs'), encoding='utf-8') as f:
            text = f.read()
        self.assertEqual(len(facts['signatures']), text.count('new CodeSignature('))
        self.assertGreater(facts['time_date_stamp'], 0)
        self.assertGreater(facts['size_of_image'], 0)
        for s in facts['signatures']:
            self.assertGreater(len(s['bytes']), 0)

    def test_inline_checks_found(self):
        facts = cg.load_supported(REPO)
        names = set(c['source'].split(':')[0] for c in facts['inline_checks'])
        self.assertTrue(names, 'no inline code checks found')
        self.assertNotIn('Addresses.cs', names)
        # Every place in a list checked with VerifyCalls is a call to the same function.
        calls = [c for c in facts['inline_checks'] if c['source'].startswith('EffectSync.cs') and len(c['bytes']) == 5]
        self.assertEqual(len(calls), 40)
        targets = set(c['rva'] + 5 + struct.unpack('<i', c['bytes'][1:])[0] for c in calls)
        self.assertEqual(targets, {0x131DC0, 0x12FEE0})
        # No two checks claim different bytes for the same address.
        seen = {}
        for s in all_signatures():
            for i, b in enumerate(s['bytes']):
                self.assertEqual(seen.setdefault(s['rva'] + i, b), b, hex(s['rva'] + i))


class CallListTests(unittest.TestCase):
    SAMPLE = '''
        private const long RvaMake = 0x2000;
        public static readonly int[] Places =
        {
            0x1000,          // not 0x9999
            0x3000, 0x3010,
        };
        void F() { VerifyCalls(Places, RvaMake); }
    '''

    def test_places_and_target(self):
        checks = cg.parse_inline_checks('x/Some.cs', self.SAMPLE)
        self.assertEqual([c['rva'] for c in checks], [0x1000, 0x3000, 0x3010])
        self.assertEqual([c['source'] for c in checks], ['Some.cs:5', 'Some.cs:6', 'Some.cs:6'])
        self.assertEqual(checks[0]['bytes'], b'\xE8' + struct.pack('<i', 0x2000 - 0x1005))
        self.assertEqual(checks[2]['bytes'], b'\xE8' + struct.pack('<i', 0x2000 - 0x3015))

    def test_a_list_that_is_gone(self):
        with self.assertRaises(ValueError):
            cg.parse_inline_checks('x/Some.cs', self.SAMPLE.replace('int[] Places', 'int[] Others'))
        with self.assertRaises(ValueError):
            cg.parse_inline_checks('x/Some.cs', self.SAMPLE.replace('long RvaMake =', 'long RvaOther ='))


class InstallerConstantsTests(unittest.TestCase):
    """The installers check the same build as the mod: scripts/common.ps1 and scripts/common.sh against Addresses.cs
    (tools/test-install.ps1 and test-install.sh check this too, on Windows and in the Linux job)."""

    def setUp(self):
        self.facts = cg.load_supported(REPO)

    def read(self, *parts):
        with open(os.path.join(REPO, *parts), encoding='utf-8') as f:
            return f.read()

    def test_common_ps1(self):
        text = self.read('scripts', 'common.ps1')
        stamp = re.search(r'\$script:SupportedTimeDateStamp\s*=\s*0x([0-9A-Fa-f]+)', text)
        size = re.search(r'\$script:SupportedSizeOfImage\s*=\s*0x([0-9A-Fa-f]+)', text)
        name = re.search(r"\$script:GameExeName\s*=\s*'([^']+)'", text)
        self.assertEqual(int(stamp.group(1), 16), self.facts['time_date_stamp'])
        self.assertEqual(int(size.group(1), 16), self.facts['size_of_image'])
        self.assertEqual(name.group(1), cg.GAME_EXE_NAME)

    def test_common_sh(self):
        text = self.read('scripts', 'common.sh')
        stamp = re.search(r'SUPPORTED_STAMP=\$\(\(0x([0-9A-Fa-f]+)\)\)', text)
        size = re.search(r'SUPPORTED_SIZE=\$\(\(0x([0-9A-Fa-f]+)\)\)', text)
        name = re.search(r"GAME_EXE_NAME='([^']+)'", text)
        self.assertEqual(int(stamp.group(1), 16), self.facts['time_date_stamp'])
        self.assertEqual(int(size.group(1), 16), self.facts['size_of_image'])
        self.assertEqual(name.group(1), cg.GAME_EXE_NAME)


if __name__ == '__main__':
    unittest.main()
