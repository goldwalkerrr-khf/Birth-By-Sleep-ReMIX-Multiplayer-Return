"""Tests for tools/re/psp/iso9660.py, on tiny synthetic ISO9660 images only (no game files).

Run from the repository root with Python 3 (standard library only):

    python tools/re/psp/test_iso9660.py

Each test writes a small image to a temporary folder: a primary volume descriptor at sector 16 and directory sectors
built here, then lists or extracts it with the tool. Covered: a normal listing and extraction; record names that
would leave the output folder ('..', '.', an empty name, '/', '\\' or ':' in a name) are refused and nothing is written
outside it; a directory record that points back at a directory already being read is refused instead of recursing.
"""

import importlib.util
import os
import struct
import subprocess
import sys
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
TOOL = os.path.join(HERE, 'iso9660.py')
SECTOR = 2048


def load_tool():
    spec = importlib.util.spec_from_file_location('iso9660', TOOL)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


iso9660 = load_tool()


def record(lba, size, is_dir, name):
    """One ISO9660 directory record (both-endian LBA and size, flags, name padded to an even record length)."""
    name = name if isinstance(name, bytes) else name.encode('latin1')
    ln = 33 + len(name)
    if ln % 2:
        ln += 1
    rec = bytearray(ln)
    rec[0] = ln
    struct.pack_into('<I', rec, 2, lba)
    struct.pack_into('>I', rec, 6, lba)
    struct.pack_into('<I', rec, 10, size)
    struct.pack_into('>I', rec, 14, size)
    rec[25] = 2 if is_dir else 0
    rec[32] = len(name)
    rec[33:33 + len(name)] = name
    return bytes(rec)


def directory(self_lba, parent_lba, entries):
    """A one-sector directory: the '\\x00' and '\\x01' entries, then entries as (lba, size, is_dir, name)."""
    data = record(self_lba, SECTOR, True, b'\x00') + record(parent_lba, SECTOR, True, b'\x01')
    for e in entries:
        data += record(*e)
    assert len(data) <= SECTOR
    return data + bytes(SECTOR - len(data))


def make_iso(path, sectors, root_lba=20):
    """Writes an image: sectors maps an LBA to its bytes; the PVD at 16 names root_lba as the root directory."""
    total = max(sectors) + 1
    img = bytearray(total * SECTOR)
    pvd = bytearray(SECTOR)
    pvd[0] = 1
    pvd[1:6] = b'CD001'
    pvd[6] = 1
    pvd[156:156 + 34] = record(root_lba, SECTOR, True, b'\x00')
    img[16 * SECTOR:17 * SECTOR] = pvd
    for lba, data in sectors.items():
        img[lba * SECTOR:lba * SECTOR + len(data)] = data
    with open(path, 'wb') as f:
        f.write(img)


def run_tool(*args):
    return subprocess.run([sys.executable, '-I', TOOL] + list(args), stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                          universal_newlines=True, timeout=60)


def all_files(top):
    out = []
    for d, _, files in os.walk(top):
        for f in files:
            out.append(os.path.relpath(os.path.join(d, f), top).replace(os.sep, '/'))
    return sorted(out)


def outside(top):
    """Files under top that are not in the output folder work/out."""
    return [p for p in all_files(top) if not p.startswith('work/out/')]


class Iso9660Tests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.iso = os.path.join(self.tmp.name, 'test.iso')
        self.out = os.path.join(self.tmp.name, 'work', 'out')

    def image_with_file_named(self, name):
        """Root holds A.TXT;1 and SUB/ (which holds a file with the given raw name)."""
        make_iso(self.iso, {
            20: directory(20, 20, [(30, 5, False, 'A.TXT;1'), (21, SECTOR, True, 'SUB')]),
            21: directory(21, 20, [(31, 4, False, name)]),
            30: b'hello',
            31: b'data',
        })

    def test_lists_and_extracts_a_normal_image(self):
        self.image_with_file_named('B.BIN;1')
        listing = run_tool(self.iso)
        self.assertEqual(listing.returncode, 0, listing.stderr)
        self.assertIn('/A.TXT', listing.stdout)
        self.assertIn('/SUB/B.BIN', listing.stdout)
        result = run_tool(self.iso, self.out)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(all_files(self.out), ['A.TXT', 'SUB/B.BIN'])
        with open(os.path.join(self.out, 'SUB', 'B.BIN'), 'rb') as f:
            self.assertEqual(f.read(), b'data')
        with open(os.path.join(self.out, 'A.TXT'), 'rb') as f:
            self.assertEqual(f.read(), b'hello')

    def test_extracts_only_the_wanted_files(self):
        self.image_with_file_named('B.BIN;1')
        result = run_tool(self.iso, self.out, 'B.BIN')
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(all_files(self.out), ['SUB/B.BIN'])

    def assert_refused(self, name):
        self.image_with_file_named(name)
        before = outside(self.tmp.name)
        result = run_tool(self.iso, self.out)
        self.assertNotEqual(result.returncode, 0, 'name %r was accepted' % name)
        self.assertNotIn('Traceback', result.stderr)
        self.assertIn('unsafe name', result.stderr)
        # Nothing outside the output folder: the only new files may be the ones written into it before the refusal.
        self.assertEqual(outside(self.tmp.name), before, 'name %r wrote outside the output folder' % name)
        listing = run_tool(self.iso)
        self.assertNotEqual(listing.returncode, 0, 'name %r was listed' % name)

    def test_refuses_a_parent_folder_name(self):
        self.assert_refused('..')

    def test_refuses_a_name_climbing_out_through_slashes(self):
        self.assert_refused('../../ESCAPE.TXT;1')

    def test_refuses_an_absolute_name(self):
        self.assert_refused('/ESCAPE.TXT')

    def test_refuses_backslashes_and_drive_letters(self):
        self.assert_refused('..\\..\\ESCAPE.TXT')
        self.assert_refused('C:ESCAPE.TXT')

    def test_refuses_dot_and_empty_names(self):
        self.assert_refused('.')
        self.assert_refused(';1')

    def test_refuses_a_parent_folder_directory(self):
        make_iso(self.iso, {
            20: directory(20, 20, [(21, SECTOR, True, '..')]),
            21: directory(21, 20, [(31, 4, False, 'ESCAPE.TXT;1')]),
            31: b'data',
        })
        before = outside(self.tmp.name)
        result = run_tool(self.iso, self.out)
        self.assertNotEqual(result.returncode, 0)
        self.assertIn('unsafe name', result.stderr)
        self.assertEqual(outside(self.tmp.name), before)

    def test_refuses_a_directory_loop(self):
        # SUB points back at the root's sector, so reading it would list the root again without end.
        make_iso(self.iso, {
            20: directory(20, 20, [(30, 5, False, 'A.TXT;1'), (20, SECTOR, True, 'SUB')]),
            30: b'hello',
        })
        iso = iso9660.Iso(self.iso)
        self.addCleanup(iso.f.close)
        with self.assertRaises(ValueError) as caught:
            list(iso.walk())
        self.assertIn('loop', str(caught.exception))
        result = run_tool(self.iso)
        self.assertNotEqual(result.returncode, 0)
        self.assertIn('loop', result.stderr)
        self.assertNotIn('Traceback', result.stderr)

    def test_the_same_directory_twice_is_not_a_loop(self):
        # Two names for one directory sector (as hard links would be) are listed twice; only a cycle is refused.
        make_iso(self.iso, {
            20: directory(20, 20, [(21, SECTOR, True, 'ONE'), (21, SECTOR, True, 'TWO')]),
            21: directory(21, 20, [(31, 4, False, 'B.BIN;1')]),
            31: b'data',
        })
        listing = run_tool(self.iso)
        self.assertEqual(listing.returncode, 0, listing.stderr)
        self.assertIn('/ONE/B.BIN', listing.stdout)
        self.assertIn('/TWO/B.BIN', listing.stdout)


if __name__ == '__main__':
    unittest.main()
