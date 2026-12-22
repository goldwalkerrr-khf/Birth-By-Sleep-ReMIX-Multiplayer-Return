"""Minimal ISO9660 reader: list files / extract one or all (PSP UMD images).

Record names are checked before use: a name that is empty, '.' or '..', or holds '/', '\\' or ':', is refused, and so
is a directory that points back at one already being read. Every extracted path must stay inside the output folder.
A walk stops with an error past MAX_DEPTH nested directories or MAX_RECORDS directory records read, and a record cut
short (by the end of the image, or by a length byte smaller than its fields and name) is refused."""
import struct, sys, os
SECTOR = 2048
MAX_DEPTH = 64          # nested directories below the root (ISO9660 itself allows 8)
MAX_RECORDS = 1000000   # directory records read in one walk, the '.' and '..' entries included
def check_name(name):
    if name in ('', '.', '..') or any(c in name for c in '/\\:\x00'):
        raise ValueError('unsafe name in the image: %r' % name)
    return name
def target_path(dest, p):
    root = os.path.realpath(dest)
    target = os.path.realpath(os.path.join(root, *[check_name(n) for n in p.lstrip('/').split('/')]))
    if not target.startswith(root + os.sep):
        raise ValueError('path leaves the output folder: %r' % p)
    return target
class Iso:
    def __init__(self, path):
        self.f = open(path, 'rb')
        self.records = 0
        pvd = self.read(16, SECTOR)
        if len(pvd) < SECTOR or pvd[1:6] != b'CD001':
            raise ValueError('not an ISO9660 image: %s' % path)
        self.root = self.parse_record(pvd, 156)
        if self.root is None or not self.root['dir']:
            raise ValueError('not an ISO9660 image (no root directory): %s' % path)
    def read(self, lba, size):
        self.f.seek(lba * SECTOR); return self.f.read(size)
    def parse_record(self, buf, off):
        ln = buf[off]
        if ln == 0: return None
        if ln < 33 or off + ln > len(buf) or 33 + buf[off+32] > ln:
            raise ValueError('truncated directory record at byte %d of a directory' % off)
        lba = struct.unpack_from('<I', buf, off+2)[0]
        size = struct.unpack_from('<I', buf, off+10)[0]
        flags = buf[off+25]
        nlen = buf[off+32]
        name = buf[off+33:off+33+nlen].decode('latin1').split(';')[0]
        return dict(len=ln, lba=lba, size=size, dir=bool(flags & 2), name=name)
    def listdir(self, rec):
        data = self.read(rec['lba'], rec['size'])
        off = 0; out = []
        while off < len(data):
            if data[off] == 0:
                off = (off // SECTOR + 1) * SECTOR; continue
            self.records += 1
            if self.records > MAX_RECORDS:
                raise ValueError('more than %d directory records in one walk' % MAX_RECORDS)
            r = self.parse_record(data, off)
            off += r['len']
            if r['name'] in ('\x00', '\x01'): continue
            out.append(r)
        return out
    def walk(self):
        self.records = 0
        return self.walk_dir(self.root, '', ())
    def walk_dir(self, rec, prefix, open_dirs):
        open_dirs = open_dirs + (rec['lba'],)
        for r in self.listdir(rec):
            p = prefix + '/' + check_name(r['name'])
            if r['dir']:
                if r['lba'] in open_dirs: raise ValueError('directory loop in the image at %s' % p)
                if len(open_dirs) > MAX_DEPTH:
                    raise ValueError('directories nested deeper than %d levels at %s' % (MAX_DEPTH, p))
                yield from self.walk_dir(r, p, open_dirs)
            else: yield p, r
    def extract(self, rec, dest):
        os.makedirs(os.path.dirname(dest), exist_ok=True)
        remaining = rec['size']; lba = rec['lba']
        with open(dest, 'wb') as o:
            while remaining > 0:
                n = min(remaining, 64 * SECTOR)
                o.write(self.read(lba, n)); lba += n // SECTOR; remaining -= n
def main(argv):
    iso = Iso(argv[0])
    if len(argv) == 1:
        for p, r in iso.walk(): print('%10d  lba=%7d  %s' % (r['size'], r['lba'], p))
    else:
        dest = argv[1]; wanted = argv[2:] or None
        for p, r in iso.walk():
            if wanted is None or any(p.upper().endswith(w.upper()) for w in wanted):
                iso.extract(r, target_path(dest, p)); print('extracted', p)
if __name__ == '__main__':
    try: main(sys.argv[1:])
    except (ValueError, OSError, IndexError) as e:
        print('iso9660: %s' % e, file=sys.stderr); sys.exit(1)
