import sys
sys.path.insert(0,'.')
from bbs import *
out = open('full.asm','w')
sn, va0, vs, rp, rs = SEC['.text']
starts = set(f[0]+IMAGEBASE for f in FUNCS)
code = data[rp:rp+vs]
base = IMAGEBASE+va0
pos = 0
while pos < len(code):
    n=0
    for ins in md.disasm(code[pos:], base+pos):
        if ins.address in starts: out.write("\n;---- func %x\n" % ins.address)
        out.write(fmt(ins)+"\n")
        pos = ins.address + ins.size - base
        n+=1
    if pos < len(code):
        # skip undecodable byte
        out.write("%x: db %02x\n" % (base+pos, code[pos])); pos += 1
out.close()
