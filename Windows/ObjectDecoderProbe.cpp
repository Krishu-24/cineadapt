#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <stdio.h>
#include <vector>
#include <algorithm>
#include "../Streaming/TrueHDObjects.h"
// The managed renderer parses this exact record size (CineAdapt.Core ObjectBlocks.RecordSize).
static_assert(sizeof(CAObjectBlock)==13352,"CAObjectBlock layout changed; update ObjectBlocks.RecordSize and offsets");
int WINAPI wWinMain(HINSTANCE,HINSTANCE,PWSTR,int) {
    SetErrorMode(SEM_FAILCRITICALERRORS|SEM_NOGPFAULTERRORBOX|SEM_NOOPENFILEERRORBOX);
    wchar_t path[32768]; DWORD n=GetModuleFileNameW(NULL,path,32768);
    if(!n||n>=32768) return 2;
    wchar_t* slash=wcsrchr(path,L'\\'); if(!slash) return 2;
    wcscpy_s(slash+1,32768-(slash+1-path),L"cineadapt_objects.dll");
    HMODULE library=LoadLibraryExW(path,NULL,LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR|LOAD_LIBRARY_SEARCH_SYSTEM32);
    if(!library) return 3;
    auto create=(void*(*)())GetProcAddress(library,"ca_objects_create");
    auto destroy=(void(*)(void*))GetProcAddress(library,"ca_objects_destroy");
    auto push=(int(*)(void*,const uint8_t*,size_t,int64_t))GetProcAddress(library,"ca_objects_push");
    auto pull=(int(*)(void*,CAObjectBlock*))GetProcAddress(library,"ca_objects_pull");
    if(!create||!destroy||!push||!pull) return 4;
    std::vector<uint8_t> bytes; uint8_t buffer[65536]; DWORD count=0;
    while(ReadFile(GetStdHandle(STD_INPUT_HANDLE),buffer,sizeof(buffer),&count,NULL)&&count) {
        if(bytes.size()+count>2097152) return 1;
        bytes.insert(bytes.end(),buffer,buffer+count);
    }
    if(bytes.empty()) return 1;
    // "--blocks": write each decoded block (raw records) to stdout instead of the summary. Output is capped.
    bool dump=wcsstr(GetCommandLineW(),L"--blocks")!=NULL; const unsigned long long dumpLimit=64ULL*1024*1024; unsigned long long dumped=0;
    void* decoder=create(); if(!decoder) return 5;
    CAObjectBlock block={}; uint64_t frames=0,positions=0,digest=0xcbf29ce484222325ULL,sourceFrame=0; uint16_t lanes=0; int status=0;
    for(size_t offset=0;offset<bytes.size()&&status>=0;offset+=sizeof(buffer)) {
        size_t length=std::min(sizeof(buffer),bytes.size()-offset);
        status=push(decoder,bytes.data()+offset,length,(int64_t)(sourceFrame*1000000/48000));
        if(status<0) break;
        for(int budget=0;budget<65536;budget++) {
            status=pull(decoder,&block); if(status==0||status<0) break; if(status==2) continue;
            if(block.frames>CA_OBJECT_FRAMES||block.lanes>CA_OBJECT_LANES||!block.lanes||block.events>CA_OBJECT_EVENTS) { status=-100; break; }
            if(dump) {
                if(dumped+sizeof(block)>dumpLimit) { status=-101; break; }
                DWORD wrote=0; if(!WriteFile(GetStdHandle(STD_OUTPUT_HANDLE),&block,sizeof(block),&wrote,NULL)||wrote!=sizeof(block)) { status=-102; break; }
                dumped+=sizeof(block);
            }
            sourceFrame=block.start+block.frames; frames+=block.frames; positions+=block.events; lanes=block.lanes;
            for(unsigned frame=0;frame<block.frames;frame++) for(unsigned lane=0;lane<block.lanes;lane++) {
                uint32_t sample=(uint32_t)block.pcm[frame][lane];
                for(int byte=0;byte<4;byte++) digest=(digest^((sample>>(8*byte))&255))*0x100000001b3ULL;
            }
        }
    }
    destroy(decoder); FreeLibrary(library);
    if(dump) return status>=0&&frames>0 ? 0 : 1;
    char json[512]; int size=sprintf_s(json,"{\"frames\":%llu,\"lanes\":%u,\"positions\":%llu,\"digest\":\"%016llx\",\"status\":%d}\n",frames,lanes,positions,digest,status);
    DWORD written=0; WriteFile(GetStdHandle(STD_OUTPUT_HANDLE),json,size,&written,NULL);
    return status>=0&&frames>0 ? 0 : 1;
}
