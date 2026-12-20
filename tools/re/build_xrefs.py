import sys, pickle, time
sys.path.insert(0, '.')
from bbs import *
t0=time.time()
refs = {}   # target_va -> list of (from_va)
calls = {}  # func_start_va -> list of call targets
text = SEC['.text']
cnt=0
for (b,e,u) in FUNCS:
    if secof(b) != '.text': continue
    va = b+IMAGEBASE
    code = rd(va, e-b)
    fl=[]
    for ins in md.disasm(code, va):
        t = ins_target(ins)
        if t is not None:
            refs.setdefault(t, []).append(ins.address)
            if ins.mnemonic=='call': fl.append(t)
        cnt+=1
    calls[va]=fl
pickle.dump((refs, calls), open('xrefs.pkl','wb'))
print("insns", cnt, "targets", len(refs), "funcs", len(calls), "time %.1fs"%(time.time()-t0))
