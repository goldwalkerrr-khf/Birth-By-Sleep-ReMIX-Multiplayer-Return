import struct, sys
path = sys.argv[1]
data = open(path,'rb').read()
pe = struct.unpack_from('<I', data, 0x3c)[0]
assert data[pe:pe+4] == b'PE\0\0'
machine, nsec, ts, _, _, optsz, chars = struct.unpack_from('<HHIIIHH', data, pe+4)
opt = pe+24
magic = struct.unpack_from('<H', data, opt)[0]
print("machine=%x nsec=%d timestamp=%d optmagic=%x" % (machine, nsec, ts, magic))
import datetime; print("link time:", datetime.datetime.utcfromtimestamp(ts))
imagebase = struct.unpack_from('<Q', data, opt+24)[0]
print("imagebase=%x" % imagebase)
ddir = opt + 112
dirs = [struct.unpack_from('<II', data, ddir+8*i) for i in range(16)]
sec_off = opt + optsz
secs=[]
for i in range(nsec):
    name, vsize, va, rsize, rptr = struct.unpack_from('<8sIIII', data, sec_off+40*i)
    secs.append((name.rstrip(b'\0').decode(), va, vsize, rptr, rsize))
    print("  sec %-8s va=%08x vsz=%08x raw=%08x rsz=%08x" % (name.rstrip(b'\0').decode(), va, vsize, rptr, rsize))
def rva2off(rva):
    for n,va,vs,rp,rs in secs:
        if va <= rva < va+max(vs,rs): return rva-va+rp
    return None
def cstr(off):
    e = data.index(b'\0', off); return data[off:e].decode('latin1')
imp_rva = dirs[1][0]
off = rva2off(imp_rva)
while True:
    oft, t, fc, name, ft = struct.unpack_from('<IIIII', data, off)
    if name == 0: break
    dll = cstr(rva2off(name))
    thunk = rva2off(oft or ft)
    funcs=[]
    while True:
        v = struct.unpack_from('<Q', data, thunk)[0]
        if v == 0: break
        if v & (1<<63): funcs.append('#%d' % (v & 0xffff))
        else: funcs.append(cstr(rva2off(v & 0x7fffffff)+2))
        thunk += 8
    print("%s (%d): %s" % (dll, len(funcs), ', '.join(funcs) if len(funcs) < 400 else '...'))
    off += 20
