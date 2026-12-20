"""Disassemble a PSP ELF's code and build call/reference indexes (MIPS32 LE, VFPU ops skipped as data)."""
import sys, json, pickle, struct, re
from capstone import Cs, CS_ARCH_MIPS, CS_MODE_MIPS32, CS_MODE_LITTLE_ENDIAN
sys.path.insert(0, '.')
from pspelf import PspElf
path, tag = sys.argv[1], sys.argv[2]
e = PspElf(path)
md = Cs(CS_ARCH_MIPS, CS_MODE_MIPS32 + CS_MODE_LITTLE_ENDIAN)
md.skipdata = True
names = json.load(open('psp_stub_names.json')) if tag == 'eboot' else {}
names = {int(k, 16): v for k, v in names.items()}
text = e.sec('.text')
code = e.data[text['off']: text['off'] + text['size']]
base = text['addr']
calls = {}      # target -> [callers]
refs = {}       # data address -> [insn addrs] (lui/addiu pairs, gp-relative)
out = open(tag + '.asm', 'w')
lui = {}        # reg -> (value, addr)
GP = 0x08bbc830
starts = set()
cnt = 0
for ins in md.disasm(code, base):
    cnt += 1
    m, ops = ins.mnemonic, ins.op_str
    note = ''
    if m == 'jal':
        t = int(ops, 16); calls.setdefault(t, []).append(ins.address); starts.add(t)
        if t in names: note = '   ; ' + names[t]
    if m == 'lui':
        r, imm = ops.split(', '); lui[r] = (int(imm, 16) << 16, ins.address)
    elif m in ('addiu', 'ori') and ops.count(',') == 2:
        d, s, imm = [x.strip() for x in ops.split(',')]
        if s in lui:
            v = lui[s][0] + (int(imm, 16) if m == 'ori' else struct.unpack('<h', struct.pack('<H', int(imm, 16) & 0xffff))[0] if not imm.startswith('-') else int(imm, 16))
            refs.setdefault(v & 0xffffffff, []).append(ins.address); note = '   ; =%08x' % (v & 0xffffffff)
    mm = re.match(r'(\$\w+), (-?0x[0-9a-f]+|-?\d+)\((\$\w+)\)', ops)
    if mm and m[0] in 'ls' and m not in ('lui',):
        reg = mm.group(3); off = int(mm.group(2), 0)
        if reg == '$gp': v = (GP + off) & 0xffffffff; refs.setdefault(v, []).append(ins.address); note = '   ; gp->%08x' % v
        elif reg in lui: v = (lui[reg][0] + off) & 0xffffffff; refs.setdefault(v, []).append(ins.address); note = '   ; ->%08x' % v
    if m in ('jr', 'j', 'b', 'jal', 'jalr'): pass
    out.write('%08x: %-8s %s%s\n' % (ins.address, m, ops, note))
    # invalidate lui tracking for regs written by non-lui instructions (approximate)
    if m not in ('lui',) and ops:
        dst = ops.split(',')[0].strip()
        if dst in lui and m not in ('sw', 'sh', 'sb', 'swc1', 'beq', 'bne', 'jr', 'jalr') and lui[dst][1] != ins.address: lui.pop(dst, None)
out.close()
pickle.dump(dict(calls=calls, refs=refs, starts=sorted(starts)), open(tag + '_xrefs.pkl', 'wb'))
print('instructions', cnt, 'call targets', len(calls), 'data refs', len(refs))
