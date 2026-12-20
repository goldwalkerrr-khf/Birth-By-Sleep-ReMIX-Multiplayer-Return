import re, sys
data = open(sys.argv[1],'rb').read()
pat = re.compile(rb'[\x20-\x7e]{5,}')
out = open(sys.argv[2],'w', encoding='latin1')
for m in pat.finditer(data):
    out.write("%08x %s\n" % (m.start(), m.group().decode('latin1')))
# UTF-16LE strings
pat16 = re.compile(rb'(?:[\x20-\x7e]\x00){5,}')
for m in pat16.finditer(data):
    out.write("%08x W %s\n" % (m.start(), m.group().decode('utf-16le')))
out.close()
