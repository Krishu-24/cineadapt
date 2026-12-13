#include <windows.h>
#include <stdint.h>
#include <stdio.h>
#include <vector>

// Header evidence only. No allocations or seeks derived from element lengths.
static bool vint(const std::vector<unsigned char>& b,size_t& p,uint64_t& v,bool id,bool& unknown) {
    if(p>=b.size()||b[p]==0)return false;
    unsigned char mask=0x80;unsigned n=1;while(!(b[p]&mask)){mask>>=1;++n;}
    if(n>8||(id&&n>4)||n>b.size()-p)return false;
    v=id ? b[p] : b[p]&(mask-1);++p;
    for(unsigned i=1;i<n;i++)v=(v<<8)|b[p++];
    unknown=!id&&v==((uint64_t(1)<<(7*n))-1);return true;
}
struct Element { uint64_t id, size; size_t body; };
static bool header(const std::vector<unsigned char>& data, size_t offset, Element& out) {
    bool unknown;
    if (!vint(data,offset,out.id,true,unknown) || !vint(data,offset,out.size,false,unknown) || unknown) return false;
    out.body = offset;
    return true;
}
static bool field(const std::vector<unsigned char>& data, size_t begin, size_t end,
                  uint64_t wanted, Element& found) {
    for (unsigned count=0; begin<end && count<1024; ++count) {
        Element item;
        if (!header(data,begin,item) || item.body>end || item.size>end-item.body) break;
        if (item.id==wanted) { found=item; return true; }
        begin=item.body+size_t(item.size);
    }
    return false;
}
static uint64_t number(const std::vector<unsigned char>& data, Element e) {
    if (!e.size || e.size>8) return UINT64_MAX;
    uint64_t value=0;
    for (size_t i=0;i<e.size;i++) value=(value<<8)|data[e.body+i];
    return value;
}
// Walk top-level sizes without reading payloads. Only advertise a timestamp
// for a complete cluster containing a keyframe of the sole video track.
static double partialLimit(HANDLE file,uint64_t offset,uint64_t length) {
    const ULONGLONG deadline=GetTickCount64()+1200;
    uint64_t scale=1000000, video=0;
    double limit=0;
    std::vector<unsigned char> prefix;
    for (unsigned i=0; i<32768 && offset<length && GetTickCount64()<deadline; i++) {
        LARGE_INTEGER position; position.QuadPart=offset;
        if(!SetFilePointerEx(file,position,NULL,FILE_BEGIN)) break;
        prefix.resize(size_t((std::min)(uint64_t(4096),length-offset)));
        DWORD got=0;
        if(!ReadFile(file,prefix.data(),DWORD(prefix.size()),&got,NULL)) break;
        prefix.resize(got);
        Element top,item;
        if(!header(prefix,0,top) || top.body>length-offset || top.size>length-offset-top.body) break;
        size_t end=size_t((std::min)(uint64_t(prefix.size()),top.body+top.size));
        if(top.id==0x1549a966) {
            if(top.body+top.size>end) break;
            if(field(prefix,top.body,end,0x2ad7b1,item))scale=number(prefix,item);
            if(!scale || scale>1000000000) break;
        }
        if(top.id==0x1654ae6b) {
            // Track headers can include large codec-private fields. Read only this
            // bounded element so a second video track cannot be overlooked.
            if(top.size>2097152) break;
            position.QuadPart=offset+top.body;
            if(!SetFilePointerEx(file,position,NULL,FILE_BEGIN)) break;
            prefix.resize(size_t(top.size));
            if(!ReadFile(file,prefix.data(),DWORD(prefix.size()),&got,NULL) || got!=prefix.size())break;
            for(size_t p=0;p<prefix.size();) {
                Element entry,type,id;
                if(!header(prefix,p,entry)||entry.size>prefix.size()-entry.body)return 0;
                p=entry.body+size_t(entry.size);
                if(entry.id==0xae && field(prefix,entry.body,p,0x83,type)&&number(prefix,type)==1) {
                    if(video||!field(prefix,entry.body,p,0xd7,id))return 0;
                    video=number(prefix,id);
                }
            }
        }
        if(top.id==0x1f43b675 && video) {
            uint64_t ticks=UINT64_MAX;
            for(size_t p=top.body;p<end;) {
                if(!header(prefix,p,item)||item.body>end)break;
                if(item.id==0xe7 && item.size<=end-item.body)ticks=number(prefix,item);
                if(item.id==0xa3 && ticks<86400000000000ULL/scale) {
                    size_t pos=item.body;uint64_t track;bool unknown;
                    if(vint(prefix,pos,track,false,unknown)&&!unknown&&track==video&&pos<=end&&end-pos>=4&&item.size>=pos-item.body+4&&(prefix[pos+2]&0x86)==0x80) {
                        int16_t relative=int16_t((prefix[pos]<<8)|prefix[pos+1]);
                        double seconds=(double(ticks)+relative)*scale/1e9;
                        if(seconds>=limit)limit=seconds;
                        break;
                    }
                }
                if(item.size>end-item.body)break;
                p=item.body+size_t(item.size);
            }
        }
        offset+=top.body+top.size;
    }
    return limit;
}
int WINAPI WinMain(HINSTANCE,HINSTANCE,LPSTR,int) {
    SetErrorMode(SEM_FAILCRITICALERRORS|SEM_NOGPFAULTERRORBOX|SEM_NOOPENFILEERRORBOX);
    HANDLE input=GetStdHandle(STD_INPUT_HANDLE);LARGE_INTEGER length={};
    bool known=false,incomplete=false;uint64_t end=0;
    if(GetFileType(input)!=FILE_TYPE_DISK||!GetFileSizeEx(input,&length)||length.QuadPart<0)return 1;
    size_t cap=size_t(length.QuadPart>2097152 ? 2097152 : length.QuadPart);
    std::vector<unsigned char> bytes(cap);DWORD got=0;
    if(!ReadFile(input,bytes.data(),DWORD(cap),&got,NULL))return 1;bytes.resize(got);
    size_t p=0;bool ebml=false;
    for(unsigned count=0;count<64&&p<bytes.size();count++) {
        uint64_t id=0,size=0;bool unknown=false;
        if(!vint(bytes,p,id,true,unknown)||!vint(bytes,p,size,false,unknown))break;
        if(count==0&&id!=0x1a45dfa3)break;
        if(id==0x1a45dfa3)ebml=true;
        if(ebml&&id==0x18538067) {
            if(!unknown&&size<=UINT64_MAX-p) {known=true;end=p+size;incomplete=end>uint64_t(length.QuadPart);}break;
        }
        if(unknown||size>bytes.size()-p)break;p+=size_t(size);
    }
    double available=incomplete ? partialLimit(input,p,length.QuadPart) : 0;
    char result[256];int count=sprintf_s(result,"{\"segmentSizeKnown\":%s,\"incomplete\":%s,\"fileBytes\":%llu,\"declaredEnd\":%llu,\"indexedSeconds\":%.6f}",known?"true":"false",incomplete?"true":"false",(unsigned long long)length.QuadPart,(unsigned long long)end,available);
    DWORD written;return WriteFile(GetStdHandle(STD_OUTPUT_HANDLE),result,DWORD(count),&written,NULL)&&written==DWORD(count) ? 0 : 1;
}
