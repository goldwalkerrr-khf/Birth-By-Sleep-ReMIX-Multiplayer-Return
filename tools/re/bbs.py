# Shared helpers for analyzing the BBS PC executable
import struct, re, pickle, os, bisect
HERE = os.path.dirname(os.path.abspath(__file__))
# Game exe: override with the BBS_EXE environment variable; default = the game folder four levels up
# (<game>\STEAM\MirageNet\tools\re).
EXE = os.environ.get("BBS_EXE") or os.path.join(HERE, "..", "..", "..", "..", "KINGDOM HEARTS Birth by Sleep FINAL MIX.exe")
if not os.path.exists(EXE):
    raise SystemExit("Set BBS_EXE to the full path of 'KINGDOM HEARTS Birth by Sleep FINAL MIX.exe' (your own install).")
data = open(EXE,'rb').read()
pe = struct.unpack_from('<I', data, 0x3c)[0]
nsec = struct.unpack_from('<H', data, pe+6)[0]
optsz = struct.unpack_from('<H', data, pe+20)[0]
opt = pe+24
IMAGEBASE = struct.unpack_from('<Q', data, opt+24)[0]
dirs = [struct.unpack_from('<II', data, opt+112+8*i) for i in range(16)]
secs = []
for i in range(nsec):
    name, vsize, va, rsize, rptr = struct.unpack_from('<8sIIII', data, opt+optsz+40*i)
    secs.append((name.rstrip(b'\0').decode(), va, vsize, rptr, rsize))
SEC = {s[0]: s for s in secs}
def rva2off(rva):
    for n,va,vs,rp,rs in secs:
        if va <= rva < va+rs: return rva-va+rp
    return None
def va2off(va): return rva2off(va - IMAGEBASE)
def off2rva(off):
    for n,va,vs,rp,rs in secs:
        if rp <= off < rp+rs: return off-rp+va
    return None
def secof(rva):
    for n,va,vs,rp,rs in secs:
        if va <= rva < va+max(vs,rs): return n
def rd(va, n):
    o = va2off(va); return data[o:o+n] if o is not None else None
def q(va): return struct.unpack('<Q', rd(va,8))[0]
def d(va): return struct.unpack('<I', rd(va,4))[0]
def cstr(va, maxn=256):
    o = va2off(va)
    if o is None: return None
    e = data.find(b'\0', o, o+maxn)
    return data[o:e].decode('latin1') if e>=0 else None
# .pdata function table
pdrva, pdsz = dirs[3]
FUNCS = []
o = rva2off(pdrva)
for i in range(pdsz//12):
    b,e,u = struct.unpack_from('<III', data, o+12*i)
    FUNCS.append((b,e,u))
FUNCS.sort()
FSTARTS = [f[0] for f in FUNCS]
def func_of(rva):
    i = bisect.bisect_right(FSTARTS, rva)-1
    if i>=0 and FUNCS[i][0] <= rva < FUNCS[i][1]: return FUNCS[i]
    return None
# Capstone
from capstone import Cs, CS_ARCH_X86, CS_MODE_64
md = Cs(CS_ARCH_X86, CS_MODE_64)
def dis(va, n=None, end=None, maxinsn=400):
    if n is None:
        f = func_of(va-IMAGEBASE)
        end = (f[1]+IMAGEBASE) if f else va+0x200
        n = end - va
    code = rd(va, n)
    out=[]
    for ins in md.disasm(code, va):
        out.append(ins)
        if len(out)>=maxinsn: break
    return out
RIPRE = re.compile(r'\[rip ([+-]) (0x[0-9a-f]+)\]')
def ins_target(ins):
    m = RIPRE.search(ins.op_str)
    if m:
        disp = int(m.group(2),16) * (1 if m.group(1)=='+' else -1)
        return ins.address + ins.size + disp
    if ins.mnemonic in ('call','jmp') or ins.mnemonic.startswith('j'):
        try: return int(ins.op_str,16)
        except: return None
    return None
def fmt(ins, names=None):
    t = ins_target(ins)
    extra = ''
    if t is not None:
        s = None
        o = va2off(t)
        if names and t in names: s = names[t]
        elif o is not None and secof(t-IMAGEBASE) in ('.rdata','.data'):
            st = cstr(t, 80)
            if st and len(st)>=3 and all(32<=ord(c)<127 for c in st): s = '"%s"'%st
        if s: extra = '   ; '+s
        else: extra = '   ; ->%x'%t
    return "%x: %-8s %s%s" % (ins.address, ins.mnemonic, ins.op_str, extra)

def dis_func(va, maxbytes=0x4000, maxinsn=3000):
    """Linear disassembly from va until int3 padding (MSVC) or limit."""
    code = rd(va, maxbytes)
    out=[]
    for ins in md.disasm(code, va):
        if ins.mnemonic == 'int3': break
        out.append(ins)
        if len(out) >= maxinsn: break
    return out
