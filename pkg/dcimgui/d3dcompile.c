// imgui_impl_dx11 compiles its shaders with D3DCompile, normally linked
// from d3dcompiler.lib. MinGW (Zig's Windows libc) has no import library
// for d3dcompiler_47.dll, the compiler every Windows 10 and later ships,
// so this D3DCompile loads it at run time and forwards to it.
#include <windows.h>
#include <d3dcompiler.h>

typedef HRESULT(WINAPI* D3DCompileFn)(const void*, SIZE_T, const char*,
    const D3D_SHADER_MACRO*, ID3DInclude*, const char*, const char*, UINT,
    UINT, ID3DBlob**, ID3DBlob**);

HRESULT WINAPI D3DCompile(const void* data, SIZE_T data_size,
    const char* filename, const D3D_SHADER_MACRO* defines, ID3DInclude* include,
    const char* entrypoint, const char* target, UINT sflags, UINT eflags,
    ID3DBlob** shader, ID3DBlob** error_messages)
{
    static D3DCompileFn fn = NULL;
    if (fn == NULL) {
        HMODULE module = LoadLibraryExW(L"d3dcompiler_47.dll", NULL,
            LOAD_LIBRARY_SEARCH_SYSTEM32);
        if (module == NULL) return E_FAIL;
        fn = (D3DCompileFn)(void*)GetProcAddress(module, "D3DCompile");
        if (fn == NULL) return E_FAIL;
    }
    return fn(data, data_size, filename, defines, include, entrypoint, target,
        sflags, eflags, shader, error_messages);
}
