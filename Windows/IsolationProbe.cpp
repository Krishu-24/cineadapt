// First-party denial probe. No media parsing or network payloads.
#define WIN32_LEAN_AND_MEAN
#include <winsock2.h>
#include <windows.h>
#include <shellapi.h>
#include <stdio.h>
#pragma comment(lib,"advapi32.lib")
#pragma comment(lib,"ws2_32.lib")
#pragma comment(lib,"shell32.lib")
int WINAPI wWinMain(HINSTANCE,HINSTANCE,PWSTR,int) {
    SetErrorMode(SEM_FAILCRITICALERRORS|SEM_NOGPFAULTERRORBOX|SEM_NOOPENFILEERRORBOX);
    int argc=0; wchar_t** argv=CommandLineToArgvW(GetCommandLineW(),&argc);
    if(argc!=5) return 2;
    HANDLE token=NULL; DWORD container=0,size=0;
    bool isolated=OpenProcessToken(GetCurrentProcess(),TOKEN_QUERY,&token)&&GetTokenInformation(token,TokenIsAppContainer,&container,sizeof(container),&size)&&container;
    char capabilityBuffer[1024]={}; bool noNetworkCapabilities=token&&GetTokenInformation(token,TokenCapabilities,capabilityBuffer,sizeof(capabilityBuffer),&size)&&((TOKEN_GROUPS*)capabilityBuffer)->GroupCount==0;
    if(token) CloseHandle(token);
    char input[4]={}; DWORD count=0; bool read=ReadFile(GetStdHandle(STD_INPUT_HANDLE),input,4,&count,NULL)&&count==4;
    DWORD written=0; bool readOnly=!WriteFile(GetStdHandle(STD_INPUT_HANDLE),input,4,&written,NULL);
    HANDLE file=CreateFileW(argv[1],GENERIC_READ,FILE_SHARE_READ,NULL,OPEN_EXISTING,0,NULL);
    bool sourceDenied=file==INVALID_HANDLE_VALUE&&GetLastError()==ERROR_ACCESS_DENIED; if(file!=INVALID_HANDLE_VALUE) CloseHandle(file);
    file=CreateFileW(argv[2],GENERIC_READ,FILE_SHARE_READ,NULL,OPEN_EXISTING,0,NULL);
    bool siblingDenied=file==INVALID_HANDLE_VALUE&&GetLastError()==ERROR_ACCESS_DENIED; if(file!=INVALID_HANDLE_VALUE) CloseHandle(file);
    file=CreateFileW(argv[3],GENERIC_WRITE,0,NULL,CREATE_NEW,0,NULL);
    bool writeDenied=file==INVALID_HANDLE_VALUE&&GetLastError()==ERROR_ACCESS_DENIED; if(file!=INVALID_HANDLE_VALUE) { CloseHandle(file); DeleteFileW(argv[3]); }
    WSADATA data; WSAStartup(MAKEWORD(2,2),&data); SOCKET s=socket(AF_INET,SOCK_STREAM,IPPROTO_TCP);
    if(s!=INVALID_SOCKET) { u_long nonblocking=1; ioctlsocket(s,FIONBIO,&nonblocking); }
    sockaddr_in address={}; address.sin_family=AF_INET; address.sin_addr.s_addr=htonl(INADDR_LOOPBACK); address.sin_port=htons(9);
    int networkError=0; bool connected=false;
    if(s==INVALID_SOCKET) networkError=WSAGetLastError();
    else if(connect(s,(sockaddr*)&address,sizeof(address))==SOCKET_ERROR) {
        networkError=WSAGetLastError();
        if(networkError==WSAEWOULDBLOCK) {
            fd_set errors,writes; FD_ZERO(&errors); FD_ZERO(&writes); FD_SET(s,&errors); FD_SET(s,&writes); timeval timeout={2,0};
            int ready=select(0,NULL,&writes,&errors,&timeout); int length=sizeof(networkError); getsockopt(s,SOL_SOCKET,SO_ERROR,(char*)&networkError,&length);
            connected=ready>0&&FD_ISSET(s,&writes)&&networkError==0;
            if(ready==0) networkError=WSAETIMEDOUT;
        }
    } else connected=true;
    bool connectionAbsent=!connected;
    bool networkDenied=networkError==WSAEACCES;
    if(s!=INVALID_SOCKET) closesocket(s); WSACleanup();
    STARTUPINFOW startup={}; startup.cb=sizeof(startup); PROCESS_INFORMATION process={};
    BOOL spawned=CreateProcessW(argv[4],NULL,NULL,NULL,FALSE,CREATE_NO_WINDOW,NULL,NULL,&startup,&process);
    DWORD childError=GetLastError(); bool childDenied=!spawned&&(childError==ERROR_CHILD_PROCESS_BLOCKED||childError==ERROR_ACCESS_DISABLED_BY_POLICY||childError==ERROR_ACCESS_DENIED);
    if(spawned) { TerminateProcess(process.hProcess,1); CloseHandle(process.hThread); CloseHandle(process.hProcess); }
    char json[1024]; int length=sprintf_s(json,"{\"container\":%s,\"selectedHandleReadable\":%s,\"selectedHandleReadOnly\":%s,\"sourcePathDenied\":%s,\"siblingDenied\":%s,\"outsideWriteDenied\":%s,\"noNetworkCapabilities\":%s,\"connectionAbsent\":%s,\"networkAccessDeniedError\":%s,\"networkError\":%d,\"childDenied\":%s,\"childError\":%lu}\n",isolated?"true":"false",read?"true":"false",readOnly?"true":"false",sourceDenied?"true":"false",siblingDenied?"true":"false",writeDenied?"true":"false",noNetworkCapabilities?"true":"false",connectionAbsent?"true":"false",networkDenied?"true":"false",networkError,childDenied?"true":"false",childError);
    WriteFile(GetStdHandle(STD_OUTPUT_HANDLE),json,length,&written,NULL); LocalFree(argv);
    return isolated&&read&&readOnly&&sourceDenied&&siblingDenied&&writeDenied&&noNetworkCapabilities&&connectionAbsent&&childDenied ? 0 : 1;
}
