"""PSP ELF/PRX helper: headers, sections, module info, import stubs (library + NID + stub address)."""
import struct, sys
class PspElf:
    def __init__(self, path):
        self.data = d = open(path, 'rb').read()
        assert d[:4] == b'\x7fELF'
        (self.type, self.machine, _, self.entry, self.phoff, self.shoff, self.flags, _, self.phentsize,
         self.phnum, self.shentsize, self.shnum, self.shstrndx) = struct.unpack_from('<HHIIIIIHHHHHH', d, 16)
        self.phdrs = [struct.unpack_from('<IIIIIIII', d, self.phoff + i*self.phentsize) for i in range(self.phnum)]
        self.sections = []
        if self.shoff and self.shnum:
            raw = [struct.unpack_from('<IIIIIIIIII', d, self.shoff + i*self.shentsize) for i in range(self.shnum)]
            strtab = raw[self.shstrndx]
            for s in raw:
                name = d[strtab[4]+s[0]: d.index(b'\0', strtab[4]+s[0])].decode('latin1')
                self.sections.append(dict(name=name, type=s[1], flags=s[2], addr=s[3], off=s[4], size=s[5]))
    def sec(self, name):
        for s in self.sections:
            if s['name'] == name: return s
    def vaddr2off(self, a):
        # PRX: segment vaddr 0-based; use program headers
        for p in self.phdrs:
            ptype, off, vaddr, paddr, filesz, memsz, flags, align = p
            if ptype == 1 and vaddr <= a < vaddr + filesz: return off + (a - vaddr)
        return None
    def u32(self, a): return struct.unpack_from('<I', self.data, self.vaddr2off(a))[0]
    def cstr(self, a):
        o = self.vaddr2off(a); e = self.data.index(b'\0', o); return self.data[o:e].decode('latin1')
    def imports(self):
        s = self.sec('.lib.stub')
        out = []
        o = s['off']; end = o + s['size']
        while o < end:
            libname_p, ver, attr, entlen, varcnt, stubcnt, nids_p, stubs_p = struct.unpack_from('<IHHBBHII', self.data, o)
            lib = self.cstr(libname_p)
            for i in range(stubcnt):
                out.append((lib, self.u32(nids_p + 4*i), stubs_p + 8*i))
            o += entlen * 4
        return out
if __name__ == '__main__':
    e = PspElf(sys.argv[1])
    print('type=0x%X machine=%d entry=0x%X flags=0x%X phnum=%d shnum=%d' % (e.type, e.machine, e.entry, e.flags, e.phnum, e.shnum))
    for p in e.phdrs: print('  PH type=%x off=%x vaddr=%x filesz=%x memsz=%x flags=%x' % (p[0], p[1], p[2], p[4], p[5], p[6]))
    for s in e.sections:
        if s['name']: print('  %-28s addr=%08x off=%08x size=%08x' % (s['name'], s['addr'], s['off'], s['size']))
    libs = {}
    for lib, nid, stub in e.imports(): libs.setdefault(lib, []).append((nid, stub))
    print('imported libraries:')
    for lib, items in libs.items(): print('  %-28s %3d functions' % (lib, len(items)))
