// Coffer 程序保护加载器（原生 C，无第三方依赖）
// 编译（在 protect 目录下用 MinGW-w64 gcc）：
//   gcc -Os -s -Wall -Wextra -static-libgcc -fno-ident -municode -mwindows ProtectStub.c -o ..\Resources\protect-stub-gui.exe -lbcrypt -luser32
//   gcc -Os -s -Wall -Wextra -static-libgcc -fno-ident -municode -mconsole -DCOFFER_CONSOLE ProtectStub.c -o ..\Resources\protect-stub-console.exe -lbcrypt -luser32
//
// 文件布局：[加载器 stub][AES-256-CBC 密文][固定 768 字节尾部清单]
// 尾部清单包含：密文偏移/长度、IV、文件名、5 段混淆密钥片、HMAC-SHA256。
// 运行时：读自身尾部 -> 还原并拼合 5 段密钥片 -> 校验 HMAC -> 解密到临时目录 -> 启动目标并等待退出 -> 删除临时文件。

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <bcrypt.h>
#include <stdint.h>
#include <string.h>
#include <wchar.h>

#ifndef NT_SUCCESS
#define NT_SUCCESS(Status) (((NTSTATUS)(Status)) >= 0)
#endif

#pragma pack(push, 1)
typedef struct {
    unsigned char magic[16];          // "COFFER-PROTECT1\0"
    unsigned long long cipherOffset;  // offset 16
    unsigned long long cipherLength;  // offset 24
    unsigned char iv[16];             // offset 32
    uint32_t maskSeed;                // offset 48
    uint32_t nameChars;               // offset 52 (不含结尾 NUL)
    wchar_t name[260];                // offset 56, 520 bytes
    unsigned char shards[5][32];      // offset 576
    unsigned char hmac[32];           // offset 736
} Trailer;
#pragma pack(pop)

#define TRAILER_SIZE 768
_Static_assert(sizeof(Trailer) == TRAILER_SIZE, "Trailer layout mismatch");
#define HMAC_PREFIX_SIZE 736
#define SHARD_COUNT 5
#define SHARD_SIZE 32
#define IO_CHUNK (1024 * 1024)

static const unsigned char MAGIC[16] = { 'C','O','F','F','E','R','-','P','R','O','T','E','C','T','1',0 };

static void report_error(const wchar_t *message)
{
#ifdef COFFER_CONSOLE
    HANDLE hOut = GetStdHandle(STD_ERROR_HANDLE);
    if (hOut == NULL || hOut == INVALID_HANDLE_VALUE) {
        return;
    }
    DWORD mode = 0;
    if (GetConsoleMode(hOut, &mode)) {
        DWORD written = 0;
        WriteConsoleW(hOut, message, (DWORD)wcslen(message), &written, NULL);
        WriteConsoleW(hOut, L"\r\n", 2, &written, NULL);
        return;
    }
    int bytes = WideCharToMultiByte(CP_UTF8, 0, message, -1, NULL, 0, NULL, NULL);
    if (bytes <= 1) {
        return;
    }
    char *utf8 = (char *)HeapAlloc(GetProcessHeap(), 0, (SIZE_T)bytes);
    if (utf8 == NULL) {
        return;
    }
    if (WideCharToMultiByte(CP_UTF8, 0, message, -1, utf8, bytes, NULL, NULL) > 0) {
        DWORD written = 0;
        WriteFile(hOut, utf8, (DWORD)(bytes - 1), &written, NULL);
        WriteFile(hOut, "\r\n", 2, &written, NULL);
    }
    HeapFree(GetProcessHeap(), 0, utf8);
#else
    MessageBoxW(NULL, message, L"Coffer 程序保护", MB_OK | MB_ICONERROR);
#endif
}

static unsigned char *alloc_key_object(BCRYPT_ALG_HANDLE alg, DWORD *object_size)
{
    DWORD cb = 0;
    DWORD cbData = 0;
    if (!NT_SUCCESS(BCryptGetProperty(alg, BCRYPT_OBJECT_LENGTH, (PUCHAR)&cb, sizeof(cb), &cbData, 0))) {
        return NULL;
    }
    *object_size = cb;
    return (unsigned char *)HeapAlloc(GetProcessHeap(), 0, cb);
}

static int compute_hmac_sha256(
    const unsigned char key[32],
    const unsigned char *prefix,
    DWORD prefix_len,
    HANDLE file,
    unsigned long long offset,
    unsigned long long length,
    unsigned char out[32])
{
    BCRYPT_ALG_HANDLE alg = NULL;
    BCRYPT_HASH_HANDLE hash = NULL;
    unsigned char *hash_object = NULL;
    unsigned char *buffer = NULL;
    DWORD hash_object_size = 0;
    DWORD cbData = 0;
    int ok = 0;

    // HMAC 的密钥直接交给 BCryptCreateHash 的 pbSecret，不使用独立的对称密钥句柄。
    if (!NT_SUCCESS(BCryptOpenAlgorithmProvider(&alg, BCRYPT_SHA256_ALGORITHM, NULL, BCRYPT_ALG_HANDLE_HMAC_FLAG))) {
        goto cleanup;
    }

    if (!NT_SUCCESS(BCryptGetProperty(alg, BCRYPT_OBJECT_LENGTH, (PUCHAR)&hash_object_size, sizeof(hash_object_size), &cbData, 0))) {
        goto cleanup;
    }

    hash_object = (unsigned char *)HeapAlloc(GetProcessHeap(), 0, hash_object_size);
    if (hash_object == NULL) {
        goto cleanup;
    }
    if (!NT_SUCCESS(BCryptCreateHash(alg, &hash, hash_object, hash_object_size, (PUCHAR)key, 32, 0))) {
        goto cleanup;
    }

    if (!NT_SUCCESS(BCryptHashData(hash, (PUCHAR)prefix, prefix_len, 0))) {
        goto cleanup;
    }

    buffer = (unsigned char *)HeapAlloc(GetProcessHeap(), 0, IO_CHUNK);
    if (buffer == NULL) {
        goto cleanup;
    }

    LARGE_INTEGER li;
    li.QuadPart = (LONGLONG)offset;
    if (!SetFilePointerEx(file, li, NULL, FILE_BEGIN)) {
        goto cleanup;
    }

    unsigned long long remaining = length;
    while (remaining > 0) {
        DWORD want = remaining > IO_CHUNK ? IO_CHUNK : (DWORD)remaining;
        DWORD got = 0;
        if (!ReadFile(file, buffer, want, &got, NULL) || got == 0) {
            goto cleanup;
        }
        if (!NT_SUCCESS(BCryptHashData(hash, buffer, got, 0))) {
            goto cleanup;
        }
        remaining -= got;
    }

    if (!NT_SUCCESS(BCryptFinishHash(hash, out, 32, 0))) {
        goto cleanup;
    }
    ok = 1;

cleanup:
    if (buffer != NULL) HeapFree(GetProcessHeap(), 0, buffer);
    if (hash != NULL) BCryptDestroyHash(hash);
    if (hash_object != NULL) HeapFree(GetProcessHeap(), 0, hash_object);
    if (alg != NULL) BCryptCloseAlgorithmProvider(alg, 0);
    return ok;
}

static int constant_time_equal(const unsigned char *a, const unsigned char *b, size_t length)
{
    unsigned char diff = 0;
    for (size_t i = 0; i < length; i++) {
        diff |= (unsigned char)(a[i] ^ b[i]);
    }
    return diff == 0;
}

// 解密文件流到输出文件，去掉 PKCS#7 填充。
static int decrypt_payload(
    HANDLE input,
    unsigned long long offset,
    unsigned long long length,
    const unsigned char iv[16],
    const unsigned char key[32],
    const wchar_t *output_path)
{
    BCRYPT_ALG_HANDLE alg = NULL;
    BCRYPT_KEY_HANDLE key_handle = NULL;
    unsigned char *key_object = NULL;
    unsigned char *in_buffer = NULL;
    unsigned char *out_buffer = NULL;
    HANDLE output = INVALID_HANDLE_VALUE;
    DWORD key_object_size = 0;
    int ok = 0;

    if (length == 0 || (length % 16) != 0) {
        return 0;
    }

    if (!NT_SUCCESS(BCryptOpenAlgorithmProvider(&alg, BCRYPT_AES_ALGORITHM, NULL, 0))) {
        goto cleanup;
    }

    if (!NT_SUCCESS(BCryptSetProperty(alg, BCRYPT_CHAINING_MODE, (PUCHAR)BCRYPT_CHAIN_MODE_CBC,
                                     (ULONG)sizeof(BCRYPT_CHAIN_MODE_CBC), 0))) {
        goto cleanup;
    }

    key_object = alloc_key_object(alg, &key_object_size);
    if (key_object == NULL) {
        goto cleanup;
    }
    if (!NT_SUCCESS(BCryptGenerateSymmetricKey(alg, &key_handle, key_object, key_object_size, (PUCHAR)key, 32, 0))) {
        goto cleanup;
    }

    in_buffer = (unsigned char *)HeapAlloc(GetProcessHeap(), 0, IO_CHUNK);
    out_buffer = (unsigned char *)HeapAlloc(GetProcessHeap(), 0, IO_CHUNK);
    if (in_buffer == NULL || out_buffer == NULL) {
        goto cleanup;
    }

    LARGE_INTEGER li;
    li.QuadPart = (LONGLONG)offset;
    if (!SetFilePointerEx(input, li, NULL, FILE_BEGIN)) {
        goto cleanup;
    }

    output = CreateFileW(output_path, GENERIC_WRITE, 0, NULL, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
    if (output == INVALID_HANDLE_VALUE) {
        goto cleanup;
    }

    unsigned long long remaining = length;
    int first = 1;
    unsigned char last_block[16];
    int have_last = 0;

    while (remaining > 0) {
        DWORD want = remaining > IO_CHUNK ? IO_CHUNK : (DWORD)remaining;
        DWORD got = 0;
        if (!ReadFile(input, in_buffer, want, &got, NULL) || got == 0 || (got % 16) != 0) {
            goto cleanup;
        }

        ULONG written = 0;
        NTSTATUS st = BCryptDecrypt(
            key_handle,
            in_buffer,
            got,
            NULL,
            first ? (PUCHAR)iv : NULL,
            first ? 16 : 0,
            out_buffer,
            got,
            &written,
            0);
        if (!NT_SUCCESS(st) || written == 0) {
            goto cleanup;
        }

        memcpy(last_block, out_buffer + written - 16, 16);
        have_last = 1;

        DWORD file_written = 0;
        if (!WriteFile(output, out_buffer, written, &file_written, NULL) || file_written != written) {
            goto cleanup;
        }

        first = 0;
        remaining -= got;
    }

    if (!have_last) {
        goto cleanup;
    }

    unsigned char pad = last_block[15];
    if (pad < 1 || pad > 16) {
        goto cleanup;
    }
    for (int i = 0; i < pad; i++) {
        if (last_block[15 - i] != pad) {
            goto cleanup;
        }
    }

    LARGE_INTEGER end_pos;
    if (!GetFileSizeEx(output, &end_pos) || end_pos.QuadPart < pad) {
        goto cleanup;
    }
    end_pos.QuadPart -= pad;
    if (!SetFilePointerEx(output, end_pos, NULL, FILE_BEGIN) || !SetEndOfFile(output)) {
        goto cleanup;
    }

    ok = 1;

cleanup:
    if (output != INVALID_HANDLE_VALUE) CloseHandle(output);
    if (in_buffer != NULL) HeapFree(GetProcessHeap(), 0, in_buffer);
    if (out_buffer != NULL) HeapFree(GetProcessHeap(), 0, out_buffer);
    if (key_handle != NULL) BCryptDestroyKey(key_handle);
    if (key_object != NULL) HeapFree(GetProcessHeap(), 0, key_object);
    if (alg != NULL) BCryptCloseAlgorithmProvider(alg, 0);
    if (!ok && output != INVALID_HANDLE_VALUE) {
        DeleteFileW(output_path);
    }
    return ok;
}

static int trailer_looks_valid(const Trailer *t)
{
    if (memcmp(t->magic, MAGIC, 16) != 0) {
        return 0;
    }
    if (t->cipherLength == 0 || (t->cipherLength % 16) != 0) {
        return 0;
    }
    if (t->nameChars == 0 || t->nameChars >= 260) {
        return 0;
    }
    if ((t->nameChars == 1 && t->name[0] == L'.') ||
        (t->nameChars == 2 && t->name[0] == L'.' && t->name[1] == L'.')) {
        return 0;
    }
    for (uint32_t i = 0; i < t->nameChars; i++) {
        wchar_t c = t->name[i];
        if (c == L'\0' || c == L'/' || c == L'\\' || c == L':') {
            return 0;
        }
    }
    if (t->name[t->nameChars] != L'\0') {
        return 0;
    }
    return 1;
}

static wchar_t *build_child_command_line(const wchar_t *target_path, const wchar_t *self_path)
{
    const wchar_t *original = GetCommandLineW();
    const wchar_t *p = original;

    if (*p == L'"') {
        p++;
        while (*p != L'\0' && *p != L'"') {
            p++;
        }
        if (*p == L'"') {
            p++;
        }
    } else {
        // 未加引号的命令行：自身路径含空格时，若直接按空白切分会把路径残片当成子进程参数；
        // 优先按完整自身路径前缀跳过 argv0，匹配不上再退回按空白扫描。
        size_t self_len = wcslen(self_path);
        if (self_len > 0 && self_len <= (size_t)INT_MAX &&
            CompareStringOrdinal(original, (int)self_len, self_path, (int)self_len, TRUE) == CSTR_EQUAL &&
            (original[self_len] == L'\0' || original[self_len] == L' ' || original[self_len] == L'\t')) {
            p = original + self_len;
        } else {
            while (*p != L'\0' && *p != L' ' && *p != L'\t') {
                p++;
            }
        }
    }

    const wchar_t *rest = p;
    size_t rest_len = wcslen(rest);
    size_t target_len = wcslen(target_path);
    size_t total = 1 + target_len + 1 + rest_len + 1;
    wchar_t *command = (wchar_t *)HeapAlloc(GetProcessHeap(), HEAP_ZERO_MEMORY, total * sizeof(wchar_t));
    if (command == NULL) {
        return NULL;
    }

    command[0] = L'"';
    memcpy(command + 1, target_path, target_len * sizeof(wchar_t));
    command[1 + target_len] = L'"';
    memcpy(command + 2 + target_len, rest, (rest_len + 1) * sizeof(wchar_t));
    return command;
}

static int run_protected(void)
{
    wchar_t self_path[1024];
    DWORD self_len = GetModuleFileNameW(NULL, self_path, 1024);
    if (self_len == 0 || self_len >= 1024) {
        report_error(L"无法确定自身路径。");
        return 2;
    }

    HANDLE input = CreateFileW(self_path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                               NULL, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, NULL);
    if (input == INVALID_HANDLE_VALUE) {
        report_error(L"无法打开自身程序文件。");
        return 2;
    }

    int exit_code = 2;
    wchar_t temp_root[1024] = { 0 };
    wchar_t temp_dir[1024] = { 0 };
    wchar_t target_path[1024] = { 0 };
    wchar_t *command_line = NULL;

    LARGE_INTEGER file_size_li;
    if (!GetFileSizeEx(input, &file_size_li) || file_size_li.QuadPart < TRAILER_SIZE) {
        report_error(L"程序文件不完整，缺少保护信息。");
        goto cleanup;
    }

    unsigned long long file_size = (unsigned long long)file_size_li.QuadPart;
    LARGE_INTEGER trailer_pos;
    trailer_pos.QuadPart = (LONGLONG)(file_size - TRAILER_SIZE);
    if (!SetFilePointerEx(input, trailer_pos, NULL, FILE_BEGIN)) {
        report_error(L"读取保护信息失败。");
        goto cleanup;
    }

    Trailer trailer;
    DWORD got = 0;
    if (!ReadFile(input, &trailer, TRAILER_SIZE, &got, NULL) || got != TRAILER_SIZE) {
        report_error(L"读取保护信息失败。");
        goto cleanup;
    }

    if (!trailer_looks_valid(&trailer)) {
        report_error(L"保护信息无效：文件可能已损坏或被修改。");
        goto cleanup;
    }

    if (trailer.cipherOffset == 0 ||
        trailer.cipherLength > file_size - TRAILER_SIZE ||
        trailer.cipherOffset != file_size - TRAILER_SIZE - trailer.cipherLength) {
        report_error(L"保护信息长度不匹配：文件可能已被修改。");
        goto cleanup;
    }

    // 还原 5 段密钥片并异或拼合主密钥
    unsigned char key[32];
    memset(key, 0, sizeof(key));
    for (int i = 0; i < SHARD_COUNT; i++) {
        for (int j = 0; j < SHARD_SIZE; j++) {
            uint32_t mask = trailer.maskSeed + (uint32_t)i * 0x9E3779B1u + (uint32_t)j * 0x85EBCA6Bu;
            key[j] ^= (unsigned char)(trailer.shards[i][j] ^ (unsigned char)(mask & 0xFF));
        }
    }

    unsigned char expected_hmac[32];
    if (!compute_hmac_sha256(key, (const unsigned char *)&trailer, HMAC_PREFIX_SIZE, input,
                             trailer.cipherOffset, trailer.cipherLength, expected_hmac)) {
        report_error(L"校验保护信息失败。");
        goto cleanup;
    }
    if (!constant_time_equal(expected_hmac, trailer.hmac, 32)) {
        report_error(L"程序完整性校验失败：文件可能已被篡改。");
        goto cleanup;
    }

    DWORD temp_len = GetTempPathW(1024, temp_root);
    if (temp_len == 0 || temp_len >= 1024 || temp_len > 1024 - 64) {
        report_error(L"无法获取临时目录，或临时目录路径过长。");
        goto cleanup;
    }
    lstrcpyW(temp_dir, temp_root);
    lstrcatW(temp_dir, L"CofferProtect");
    CreateDirectoryW(temp_dir, NULL);

    WCHAR suffix[64];
    DWORD tick = (DWORD)GetTickCount64();
    int suffix_len = swprintf(suffix, 64, L"\\%08X%08X", tick, (unsigned)GetCurrentProcessId());
    if (suffix_len <= 0 || suffix_len >= 64) {
        report_error(L"无法生成临时目录名。");
        goto cleanup_temp;
    }
    lstrcatW(temp_dir, suffix);
    if (!CreateDirectoryW(temp_dir, NULL)) {
        report_error(L"无法创建临时目录。");
        goto cleanup;
    }

    if (wcslen(temp_dir) + 1 + (size_t)trailer.nameChars + 1 > 1024) {
        report_error(L"临时文件路径过长，无法释放受保护程序。");
        goto cleanup_temp;
    }
    lstrcpyW(target_path, temp_dir);
    lstrcatW(target_path, L"\\");
    lstrcatW(target_path, trailer.name);

    if (!decrypt_payload(input, trailer.cipherOffset, trailer.cipherLength, trailer.iv, key, target_path)) {
        DeleteFileW(target_path);
        RemoveDirectoryW(temp_dir);
        report_error(L"程序解密失败：文件可能已被修改。");
        goto cleanup;
    }

    command_line = build_child_command_line(target_path, self_path);
    if (command_line == NULL) {
        report_error(L"内存不足。");
        goto cleanup_temp;
    }

    STARTUPINFOW si;
    PROCESS_INFORMATION pi;
    memset(&si, 0, sizeof(si));
    memset(&pi, 0, sizeof(pi));
    si.cb = sizeof(si);

    // 以受保护程序自身所在目录作为子进程工作目录，尽量兼容依赖相对路径资源的程序。
    wchar_t self_dir[1024];
    lstrcpyW(self_dir, self_path);
    wchar_t *last_slash = wcsrchr(self_dir, L'\\');
    if (last_slash != NULL) {
        if (last_slash == self_dir + 2) {
            last_slash[1] = L'\0'; // 保留 "X:\"
        } else {
            *last_slash = L'\0';
        }
    }

    if (!CreateProcessW(target_path, command_line, NULL, NULL, TRUE, 0, NULL, self_dir, &si, &pi)) {
        DWORD err = GetLastError();
        wchar_t message[160];
        swprintf(message, 160, L"启动受保护程序失败（系统错误 %lu）。", (unsigned long)err);
        report_error(message);
        goto cleanup_temp;
    }

    WaitForSingleObject(pi.hProcess, INFINITE);
    DWORD child_exit = 0;
    GetExitCodeProcess(pi.hProcess, &child_exit);
    exit_code = (int)child_exit;
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);

cleanup_temp:
    DeleteFileW(target_path);
    RemoveDirectoryW(temp_dir);
    lstrcpyW(temp_dir, temp_root);
    lstrcatW(temp_dir, L"CofferProtect");
    RemoveDirectoryW(temp_dir); // 仅当为空时成功

cleanup:
    if (command_line != NULL) HeapFree(GetProcessHeap(), 0, command_line);
    if (input != INVALID_HANDLE_VALUE) CloseHandle(input);
    return exit_code;
}

#ifdef COFFER_CONSOLE
int wmain(void)
{
    return run_protected();
}
#else
int WINAPI wWinMain(HINSTANCE instance, HINSTANCE previous, PWSTR command_line, int show_command)
{
    (void)instance;
    (void)previous;
    (void)command_line;
    (void)show_command;
    return run_protected();
}
#endif