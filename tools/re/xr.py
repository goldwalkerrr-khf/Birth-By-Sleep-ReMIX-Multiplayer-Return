import sys, pickle
sys.path.insert(0,'.')
from bbs import *
refs, calls = pickle.load(open('xrefs.pkl','rb'))
for a in sys.argv[1:]:
    va = int(a,16)
    print("== xrefs to %x" % va)
    for src in sorted(refs.get(va, [])):
        f = func_of(src-IMAGEBASE)
        ins = next(iter(md.disasm(rd(src,16), src)))
        print("   %x in func %s : %s %s" % (src, ("%x"%(f[0]+IMAGEBASE)) if f else '?', ins.mnemonic, ins.op_str))
