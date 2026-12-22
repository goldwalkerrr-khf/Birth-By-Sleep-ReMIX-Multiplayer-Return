"""Tests for tools/re/psp/iso9660.py, on tiny synthetic ISO9660 images only (no game files).

Run from the repository root with Python 3 (standard library only):

    python tools/re/psp/test_iso9660.py

Each test writes a small image to a temporary folder: a primary volume descriptor at sector 16 and directory sectors
built here, then lists or extracts it with the tool. Covered: a normal listing and extraction; record names that
would leave the output folder ('..', '.', an empty name, '/', '\\' or ':' in a name) are refused and nothing is written
outside it; a directory record that points back at a directory already being read is refused instead of recursing;
nesting deeper than the depth cap and walks longer than the record cap end with an error; a file and a directory with
the same name, a record cut short by the end of the image or by its own length byte, a file that is not an image and a
missing file all end in one "iso9660: ..." error line without a traceback.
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

    def assert_clean_error(self, result, words):
        self.assertNotEqual(result.returncode, 0, result.stdout)
        self.assertNotIn('Traceback', result.stderr)
        self.assertTrue(result.stderr.startswith('iso9660: '), result.stderr)
        self.assertEqual(len(result.stderr.strip().splitlines()), 1, result.stderr)
        self.assertIn(words, result.stderr)

    def chain(self, levels):
        """Root, then levels nested directories named D (root at 20, level k at 20 + k), a file in the deepest one."""
        sectors = {}
        for k in range(levels + 1):
            lba = 20 + k
            if k < levels:
                entries = [(lba + 1, SECTOR, True, 'D')]
            else:
                entries = [(19, 4, False, 'B.BIN;1')]
            sectors[lba] = directory(lba, max(20, lba - 1), entries)
        sectors[19] = b'data'
        make_iso(self.iso, sectors)

    def test_nesting_at_the_depth_cap_is_listed(self):
        self.chain(iso9660.MAX_DEPTH)
        listing = run_tool(self.iso)
        self.assertEqual(listing.returncode, 0, listing.stderr)
        self.assertIn('/D' * iso9660.MAX_DEPTH + '/B.BIN', listing.stdout)

    def test_refuses_nesting_deeper_than_the_depth_cap(self):
        self.chain(iso9660.MAX_DEPTH + 1)
        iso = iso9660.Iso(self.iso)
        self.addCleanup(iso.f.close)
        with self.assertRaises(ValueError) as caught:
            list(iso.walk())
        self.assertIn('deeper than', str(caught.exception))
        self.assert_clean_error(run_tool(self.iso), 'deeper than')
        before = outside(self.tmp.name)
        self.assert_clean_error(run_tool(self.iso, self.out), 'deeper than')
        self.assertEqual(outside(self.tmp.name), before)

    def test_refuses_nesting_past_the_interpreter_stack(self):
        # 1100 levels: more than Python's default recursion limit, so only the depth cap gives a clean error.
        self.chain(1100)
        self.assert_clean_error(run_tool(self.iso), 'deeper than')

    def fan_out(self, levels):
        """Each of levels directories holds two names for the next one, so a walk would visit 2**levels paths."""
        sectors = {}
        for k in range(levels + 1):
            lba = 20 + k
            if k < levels:
                entries = [(lba + 1, SECTOR, True, 'L'), (lba + 1, SECTOR, True, 'R')]
            else:
                entries = [(19, 4, False, 'B.BIN;1')]
            sectors[lba] = directory(lba, max(20, lba - 1), entries)
        sectors[19] = b'data'
        make_iso(self.iso, sectors)

    def test_refuses_more_records_than_the_record_cap(self):
        # 2**40 paths without the cap; with it the listing stops with an error after MAX_RECORDS records.
        self.fan_out(40)
        result = run_tool(self.iso)
        self.assert_clean_error(result, 'more than %d directory records' % iso9660.MAX_RECORDS)

    def test_record_cap_counts_every_record_of_one_walk(self):
        self.fan_out(3)
        iso = iso9660.Iso(self.iso)
        self.addCleanup(iso.f.close)
        self.assertEqual(len(list(iso.walk())), 8)
        # Every record read counts, the two dot entries too: the top three levels are read 1, 2 and 4 times with 4
        # records each, the deepest 8 times with 3.
        total = 4 * (1 + 2 + 4) + 3 * 8
        self.assertEqual(iso.records, total)
        saved = iso9660.MAX_RECORDS
        self.addCleanup(setattr, iso9660, 'MAX_RECORDS', saved)
        iso9660.MAX_RECORDS = total
        self.assertEqual(len(list(iso.walk())), 8, 'a second walk starts its count again')
        iso9660.MAX_RECORDS = total - 1
        with self.assertRaises(ValueError) as caught:
            list(iso.walk())
        self.assertIn('more than %d directory records' % (total - 1), str(caught.exception))

    def test_file_and_directory_with_the_same_name(self):
        for order in ('file first', 'directory first'):
            with self.subTest(order=order):
                file_rec = (30, 5, False, 'SUB;1')
                dir_rec = (21, SECTOR, True, 'SUB')
                entries = [file_rec, dir_rec] if order == 'file first' else [dir_rec, file_rec]
                make_iso(self.iso, {
                    20: directory(20, 20, entries),
                    21: directory(21, 20, [(31, 4, False, 'B.BIN;1')]),
                    30: b'hello',
                    31: b'data',
                })
                listing = run_tool(self.iso)
                self.assertEqual(listing.returncode, 0, listing.stderr)
                self.assertIn('  /SUB\n', listing.stdout)
                self.assertIn('/SUB/B.BIN', listing.stdout)
                out = os.path.join(self.tmp.name, 'work', 'out', order.replace(' ', '-'))
                before = outside(self.tmp.name)
                result = run_tool(self.iso, out)
                self.assert_clean_error(result, 'SUB')
                self.assertEqual(outside(self.tmp.name), before)

    def test_refuses_a_record_cut_off_by_the_end_of_the_image(self):
        # The root (the last sector) ends 20 bytes into its third record.
        make_iso(self.iso, {
            30: b'hello',
            40: directory(40, 40, [(30, 5, False, 'A.TXT;1')]),
        }, root_lba=40)
        with open(self.iso, 'r+b') as f:
            f.truncate(40 * SECTOR + 34 + 34 + 20)
        iso = iso9660.Iso(self.iso)
        self.addCleanup(iso.f.close)
        with self.assertRaises(ValueError) as caught:
            list(iso.walk())
        self.assertIn('truncated', str(caught.exception))
        self.assert_clean_error(run_tool(self.iso), 'truncated')

    def test_refuses_a_record_shorter_than_its_name(self):
        rec = bytearray(record(30, 5, False, 'A.TXT;1'))
        rec[32] = 200  # a name length past the end of the record
        data = record(20, SECTOR, True, b'\x00') + record(20, SECTOR, True, b'\x01') + bytes(rec)
        make_iso(self.iso, {20: data + bytes(SECTOR - len(data)), 30: b'hello'})
        self.assert_clean_error(run_tool(self.iso), 'truncated')

    def test_refuses_a_record_shorter_than_its_fields(self):
        data = record(20, SECTOR, True, b'\x00') + record(20, SECTOR, True, b'\x01') + bytes([10]) + bytes(9)
        make_iso(self.iso, {20: data + bytes(SECTOR - len(data))})
        self.assert_clean_error(run_tool(self.iso), 'truncated')

    def test_refuses_a_file_that_is_not_an_image(self):
        with open(self.iso, 'wb') as f:
            f.write(b'not an image')
        self.assert_clean_error(run_tool(self.iso), 'not an ISO9660 image')

    def test_refuses_an_image_without_a_root_directory(self):
        make_iso(self.iso, {20: directory(20, 20, [])})
        with open(self.iso, 'r+b') as f:
            f.seek(16 * SECTOR + 156)
            f.write(bytes(34))
        self.assert_clean_error(run_tool(self.iso), 'no root directory')

    def test_a_missing_image_is_a_clean_error(self):
        self.assert_clean_error(run_tool(os.path.join(self.tmp.name, 'missing.iso')), 'missing.iso')


if __name__ == '__main__':
    unittest.main()
