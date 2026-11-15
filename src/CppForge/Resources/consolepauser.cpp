// 铸码 C++ 控制台暂停器：运行用户程序，结束后显示耗时与返回值并等待按键。
// 用法：consolepauser.exe "program.exe" [参数...]
#ifndef UNICODE
#define UNICODE
#endif
#include <windows.h>
#include <conio.h>
#include <cstdio>
#include <cstring>
#include <string>

static const wchar_t* SkipFirstArg(const wchar_t* cmd) {
    bool quoted = false;
    while (*cmd) {
        if (*cmd == L'"') quoted = !quoted;
        else if (!quoted && (*cmd == L' ' || *cmd == L'\t')) break;
        ++cmd;
    }
    while (*cmd == L' ' || *cmd == L'\t') ++cmd;
    return cmd;
}

static void PrintUtf8(const char* s) {
    DWORD n = 0;
    WriteFile(GetStdHandle(STD_OUTPUT_HANDLE), s, (DWORD)strlen(s), &n, nullptr);
}

int main() {
    SetConsoleOutputCP(CP_UTF8);
    std::wstring child = SkipFirstArg(GetCommandLineW());
    if (child.empty()) {
        PrintUtf8("用法: consolepauser \"程序.exe\" [参数]\n");
        return 1;
    }
    std::wstring title = L"铸码 C++ - " + child;
    SetConsoleTitleW(title.c_str());

    STARTUPINFOW si{};
    si.cb = sizeof(si);
    PROCESS_INFORMATION pi{};
    LARGE_INTEGER freq, t0, t1;
    QueryPerformanceFrequency(&freq);
    QueryPerformanceCounter(&t0);
    if (!CreateProcessW(nullptr, &child[0], nullptr, nullptr, TRUE, 0, nullptr, nullptr, &si, &pi)) {
        char buf[256];
        snprintf(buf, sizeof buf, "\n无法启动程序，错误代码 %lu\n按任意键关闭此窗口. . .", GetLastError());
        PrintUtf8(buf);
        _getch();
        return 1;
    }
    WaitForSingleObject(pi.hProcess, INFINITE);
    QueryPerformanceCounter(&t1);
    DWORD code = 0;
    GetExitCodeProcess(pi.hProcess, &code);
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    double secs = double(t1.QuadPart - t0.QuadPart) / double(freq.QuadPart);
    SetConsoleOutputCP(CP_UTF8);
    char buf[512];
    snprintf(buf, sizeof buf,
             "\n--------------------------------\n进程已结束，耗时 %.4f 秒，返回值 %ld (0x%lX)\n请按任意键继续. . .",
             secs, (long)code, (unsigned long)code);
    PrintUtf8(buf);
    FlushConsoleInputBuffer(GetStdHandle(STD_INPUT_HANDLE));
    _getch();
    return (int)code;
}
