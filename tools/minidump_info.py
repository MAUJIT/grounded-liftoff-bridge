import struct,sys
d=open(sys.argv[1],'rb').read()
sig,ver,n,dirrva=struct.unpack_from('<IIII',d,0)
st={}
for i in range(n):
    t,sz,rva=struct.unpack_from('<III',d,dirrva+12*i); st[t]=(sz,rva)
def s(rva):
    l=struct.unpack_from('<I',d,rva)[0]; return d[rva+4:rva+4+l].decode('utf-16le')
mods=[]
sz,rva=st[4]; c=struct.unpack_from('<I',d,rva)[0]
for i in range(c):
    b,msz,ck,ts,nrva=struct.unpack_from('<QIIII',d,rva+4+108*i); mods.append((b,msz,s(nrva)))
if 6 in st:
    sz,rva=st[6]; tid,_=struct.unpack_from('<II',d,rva)
    code,fl,rec,addr,np=struct.unpack_from('<IIQQI',d,rva+8)
    params=struct.unpack_from('<15Q',d,rva+8+32)
    print('thread',tid,'code %08x'%code,'addr %x'%addr,'params',[hex(p) for p in params[:np]])
    for b,msz,nm in mods:
        if b<=addr<b+msz: print('in module',nm,'offset %x'%(addr-b))
