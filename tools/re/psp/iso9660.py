"""Minimal ISO9660 reader: list files / extract one or all (PSP UMD images)."""
import struct, sys, os
SECTOR = 2048
class Iso:
    def __init__(self, path):
        self.f = open(path, 'rb')
        pvd = self.read(16, SECTOR)
        assert pvd[1:6] == b'CD001', 'not ISO9660'
        self.root = self.parse_record(pvd, 156)
    def read(self, lba, size):
        self.f.seek(lba * SECTOR); return self.f.read(size)
    def parse_record(self, buf, off):
        ln = buf[off]
        if ln == 0: return None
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
            r = self.parse_record(data, off)
            off += r['len']
            if r['name'] in ('\x00', '\x01'): continue
            out.append(r)
        return out
    def walk(self, rec=None, prefix=''):
        rec = rec or self.root
        for r in self.listdir(rec):
            p = prefix + '/' + r['name']
            if r['dir']: yield from self.walk(r, p)
            else: yield p, r
    def extract(self, rec, dest):
        os.makedirs(os.path.dirname(dest), exist_ok=True)
        remaining = rec['size']; lba = rec['lba']
        with open(dest, 'wb') as o:
            while remaining > 0:
                n = min(remaining, 64 * SECTOR)
                o.write(self.read(lba, n)); lba += n // SECTOR; remaining -= n
if __name__ == '__main__':
    iso = Iso(sys.argv[1])
    if len(sys.argv) == 2:
        for p, r in iso.walk(): print('%10d  lba=%7d  %s' % (r['size'], r['lba'], p))
    else:
        dest = sys.argv[2]; wanted = sys.argv[3:] or None
        for p, r in iso.walk():
            if wanted is None or any(p.upper().endswith(w.upper()) for w in wanted):
                iso.extract(r, os.path.join(dest, p.lstrip('/'))); print('extracted', p)
