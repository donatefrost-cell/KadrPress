#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shobjidl_core.h>
#include <shlwapi.h>
#include <strsafe.h>
#include <atomic>
#include <string>
#include <vector>

// {8F4C2A1E-7B39-4D62-9A51-3E8C14F0B2D7}
static const GUID CLSID_KadrPressRootCommand =
{ 0x8f4c2a1e, 0x7b39, 0x4d62, { 0x9a, 0x51, 0x3e, 0x8c, 0x14, 0xf0, 0xb2, 0xd7 } };

static HINSTANCE g_hInst = nullptr;
static std::atomic<long> g_cDllRef{ 0 };

static std::wstring GetDllDirectory()
{
    wchar_t path[MAX_PATH] = {};
    if (GetModuleFileNameW(g_hInst, path, ARRAYSIZE(path)) == 0)
        return L"";
    PathRemoveFileSpecW(path);
    return std::wstring(path);
}

static HRESULT AllocCoTaskString(const std::wstring& s, LPWSTR* ppStr)
{
    if (!ppStr) return E_POINTER;
    *ppStr = nullptr;
    size_t bytes = (s.size() + 1) * sizeof(wchar_t);
    LPWSTR p = static_cast<LPWSTR>(CoTaskMemAlloc(bytes));
    if (!p) return E_OUTOFMEMORY;
    CopyMemory(p, s.c_str(), bytes);
    *ppStr = p;
    return S_OK;
}

static std::string WideToUtf8(const std::wstring& w)
{
    if (w.empty()) return "";
    int needed = WideCharToMultiByte(CP_UTF8, 0, w.c_str(), static_cast<int>(w.size()), nullptr, 0, nullptr, nullptr);
    if (needed <= 0) return "";
    std::string out(static_cast<size_t>(needed), '\0');
    WideCharToMultiByte(CP_UTF8, 0, w.c_str(), static_cast<int>(w.size()), &out[0], needed, nullptr, nullptr);
    return out;
}

static HRESULT LaunchKadrPress(IShellItemArray* psiItemArray, const std::wstring& presetId)
{
    std::vector<std::wstring> files;
    if (psiItemArray)
    {
        DWORD count = 0;
        if (SUCCEEDED(psiItemArray->GetCount(&count)))
        {
            for (DWORD i = 0; i < count; ++i)
            {
                IShellItem* item = nullptr;
                if (SUCCEEDED(psiItemArray->GetItemAt(i, &item)) && item)
                {
                    LPWSTR filePath = nullptr;
                    if (SUCCEEDED(item->GetDisplayName(SIGDN_FILESYSPATH, &filePath)) && filePath)
                    {
                        files.emplace_back(filePath);
                        CoTaskMemFree(filePath);
                    }
                    item->Release();
                }
            }
        }
    }

    if (files.empty())
        return S_FALSE;

    wchar_t tempDir[MAX_PATH] = {};
    DWORD dirLen = GetTempPathW(ARRAYSIZE(tempDir), tempDir);
    if (dirLen == 0 || dirLen >= ARRAYSIZE(tempDir))
        return E_FAIL;

    wchar_t listPath[MAX_PATH] = {};
    StringCchPrintfW(
        listPath,
        ARRAYSIZE(listPath),
        L"%skadrpress_launch_%llu_%lu.txt",
        tempDir,
        static_cast<unsigned long long>(GetTickCount64()),
        GetCurrentProcessId());

    HANDLE hFile = CreateFileW(listPath, GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (hFile == INVALID_HANDLE_VALUE)
        return HRESULT_FROM_WIN32(GetLastError());

    std::string payload;
    for (const auto& f : files)
    {
        payload += WideToUtf8(f);
        payload += "\r\n";
    }

    DWORD written = 0;
    BOOL okWrite = WriteFile(hFile, payload.data(), static_cast<DWORD>(payload.size()), &written, nullptr);
    CloseHandle(hFile);
    if (!okWrite)
    {
        DeleteFileW(listPath);
        return HRESULT_FROM_WIN32(GetLastError());
    }

    std::wstring exePath = GetDllDirectory() + L"\\KadrPress.exe";
    std::wstring cmdLine = L"\"" + exePath + L"\" --files-list \"" + std::wstring(listPath) + L"\"";
    if (!presetId.empty())
    {
        cmdLine += L" --quick-preset \"" + presetId + L"\"";
    }

    std::vector<wchar_t> cmdBuf(cmdLine.begin(), cmdLine.end());
    cmdBuf.push_back(L'\0');

    STARTUPINFOEXW sie{};
    sie.StartupInfo.cb = sizeof(sie);
    LPPROC_THREAD_ATTRIBUTE_LIST attrList = nullptr;
    SIZE_T attrSize = 0;
    DWORD breakawayPolicy = PROCESS_CREATION_DESKTOP_APP_BREAKAWAY_OVERRIDE
                          | PROCESS_CREATION_DESKTOP_APP_BREAKAWAY_ENABLE_PROCESS_TREE;
    bool hasAttrList = false;

    InitializeProcThreadAttributeList(nullptr, 1, 0, &attrSize);
    if (attrSize > 0)
    {
        attrList = static_cast<LPPROC_THREAD_ATTRIBUTE_LIST>(HeapAlloc(GetProcessHeap(), 0, attrSize));
        if (attrList && InitializeProcThreadAttributeList(attrList, 1, 0, &attrSize))
        {
            if (UpdateProcThreadAttribute(
                    attrList,
                    0,
                    PROC_THREAD_ATTRIBUTE_DESKTOP_APP_POLICY,
                    &breakawayPolicy,
                    sizeof(breakawayPolicy),
                    nullptr,
                    nullptr))
            {
                sie.lpAttributeList = attrList;
                hasAttrList = true;
            }
            else
            {
                DeleteProcThreadAttributeList(attrList);
            }
        }
    }

    PROCESS_INFORMATION pi{};
    BOOL started = FALSE;
    if (hasAttrList)
    {
        started = CreateProcessW(
            exePath.c_str(),
            cmdBuf.data(),
            nullptr,
            nullptr,
            FALSE,
            EXTENDED_STARTUPINFO_PRESENT,
            nullptr,
            nullptr,
            &sie.StartupInfo,
            &pi);
        DeleteProcThreadAttributeList(attrList);
    }

    if (attrList)
        HeapFree(GetProcessHeap(), 0, attrList);

    if (!started)
    {
        STARTUPINFOW si{};
        si.cb = sizeof(si);
        started = CreateProcessW(
            exePath.c_str(),
            cmdBuf.data(),
            nullptr,
            nullptr,
            FALSE,
            0,
            nullptr,
            nullptr,
            &si,
            &pi);
    }

    if (!started)
    {
        DeleteFileW(listPath);
        return HRESULT_FROM_WIN32(GetLastError());
    }

    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return S_OK;
}

struct SubCommandSpec
{
    const wchar_t* title;
    const wchar_t* tooltip;
    const wchar_t* presetId;
    bool isSeparator;
    bool useAppIcon;
    GUID canonicalId;
};

// {8F4C2A1E-7B39-4D62-9A51-3E8C14F0B2D8..DD}
static const SubCommandSpec g_subCommands[] =
{
    {
        L"Открыть студию сжатия…",
        L"Настроить размер, кодек, обрезку и замену оригинала в КадрПресс",
        L"",
        false,
        true,
        { 0x8f4c2a1e, 0x7b39, 0x4d62, { 0x9a, 0x51, 0x3e, 0x8c, 0x14, 0xf0, 0xb2, 0xd8 } }
    },
    {
        L"",
        L"",
        L"",
        true,
        false,
        { 0x8f4c2a1e, 0x7b39, 0x4d62, { 0x9a, 0x51, 0x3e, 0x8c, 0x14, 0xf0, 0xb2, 0xd9 } }
    },
    {
        L"Быстро: до 10 МБ (Discord)",
        L"Сжать видео до лимита 10 МБ для Discord",
        L"discord_10mb",
        false,
        false,
        { 0x8f4c2a1e, 0x7b39, 0x4d62, { 0x9a, 0x51, 0x3e, 0x8c, 0x14, 0xf0, 0xb2, 0xda } }
    },
    {
        L"Быстро: до 25 МБ (Telegram)",
        L"Сжать видео до 25 МБ для Telegram",
        L"telegram_25mb",
        false,
        false,
        { 0x8f4c2a1e, 0x7b39, 0x4d62, { 0x9a, 0x51, 0x3e, 0x8c, 0x14, 0xf0, 0xb2, 0xdb } }
    },
    {
        L"Быстро: Баланс H.265 (RTX GPU)",
        L"Сильно уменьшить размер с сохранением чёткости на GPU",
        L"balance_h265",
        false,
        false,
        { 0x8f4c2a1e, 0x7b39, 0x4d62, { 0x9a, 0x51, 0x3e, 0x8c, 0x14, 0xf0, 0xb2, 0xdc } }
    },
    {
        L"Быстро: Макс. сжатие AV1 (RTX GPU)",
        L"Максимальное сжатие кодеком AV1 на видеокарте RTX",
        L"max_av1",
        false,
        false,
        { 0x8f4c2a1e, 0x7b39, 0x4d62, { 0x9a, 0x51, 0x3e, 0x8c, 0x14, 0xf0, 0xb2, 0xdd } }
    }
};

class KadrPressSubCommand final : public IExplorerCommand
{
public:
    explicit KadrPressSubCommand(const SubCommandSpec& spec)
        : m_refCount(1), m_spec(spec)
    {
        g_cDllRef.fetch_add(1, std::memory_order_relaxed);
    }

    ~KadrPressSubCommand()
    {
        g_cDllRef.fetch_sub(1, std::memory_order_relaxed);
    }

    // IUnknown
    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (riid == IID_IUnknown || riid == IID_IExplorerCommand)
        {
            *ppv = static_cast<IExplorerCommand*>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }

    IFACEMETHODIMP_(ULONG) AddRef() override
    {
        return static_cast<ULONG>(m_refCount.fetch_add(1, std::memory_order_relaxed) + 1);
    }

    IFACEMETHODIMP_(ULONG) Release() override
    {
        long count = m_refCount.fetch_sub(1, std::memory_order_acq_rel) - 1;
        if (count == 0)
            delete this;
        return static_cast<ULONG>(count);
    }

    // IExplorerCommand
    IFACEMETHODIMP GetTitle(IShellItemArray*, LPWSTR* ppszName) override
    {
        if (m_spec.isSeparator)
        {
            if (ppszName) *ppszName = nullptr;
            return E_NOTIMPL;
        }
        return AllocCoTaskString(m_spec.title, ppszName);
    }

    IFACEMETHODIMP GetIcon(IShellItemArray*, LPWSTR* ppszIcon) override
    {
        if (!m_spec.useAppIcon || m_spec.isSeparator)
        {
            if (ppszIcon) *ppszIcon = nullptr;
            return E_NOTIMPL;
        }
        std::wstring iconLoc = GetDllDirectory() + L"\\KadrPress.ico,0";
        return AllocCoTaskString(iconLoc, ppszIcon);
    }

    IFACEMETHODIMP GetToolTip(IShellItemArray*, LPWSTR* ppszInfotip) override
    {
        if (m_spec.isSeparator)
        {
            if (ppszInfotip) *ppszInfotip = nullptr;
            return E_NOTIMPL;
        }
        return AllocCoTaskString(m_spec.tooltip, ppszInfotip);
    }

    IFACEMETHODIMP GetCanonicalName(GUID* pguidCommandName) override
    {
        if (!pguidCommandName) return E_POINTER;
        *pguidCommandName = m_spec.canonicalId;
        return S_OK;
    }

    IFACEMETHODIMP GetState(IShellItemArray*, BOOL, EXPCMDSTATE* pCmdState) override
    {
        if (!pCmdState) return E_POINTER;
        *pCmdState = ECS_ENABLED;
        return S_OK;
    }

    IFACEMETHODIMP Invoke(IShellItemArray* psiItemArray, IBindCtx*) override
    {
        if (m_spec.isSeparator) return E_NOTIMPL;
        return LaunchKadrPress(psiItemArray, m_spec.presetId);
    }

    IFACEMETHODIMP GetFlags(EXPCMDFLAGS* pFlags) override
    {
        if (!pFlags) return E_POINTER;
        *pFlags = m_spec.isSeparator ? ECF_ISSEPARATOR : ECF_DEFAULT;
        return S_OK;
    }

    IFACEMETHODIMP EnumSubCommands(IEnumExplorerCommand** ppEnum) override
    {
        if (ppEnum) *ppEnum = nullptr;
        return E_NOTIMPL;
    }

private:
    std::atomic<long> m_refCount;
    SubCommandSpec m_spec;
};

class KadrPressEnumCommands final : public IEnumExplorerCommand
{
public:
    KadrPressEnumCommands() : m_refCount(1), m_index(0)
    {
        g_cDllRef.fetch_add(1, std::memory_order_relaxed);
    }

    ~KadrPressEnumCommands()
    {
        g_cDllRef.fetch_sub(1, std::memory_order_relaxed);
    }

    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (riid == IID_IUnknown || riid == IID_IEnumExplorerCommand)
        {
            *ppv = static_cast<IEnumExplorerCommand*>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }

    IFACEMETHODIMP_(ULONG) AddRef() override
    {
        return static_cast<ULONG>(m_refCount.fetch_add(1, std::memory_order_relaxed) + 1);
    }

    IFACEMETHODIMP_(ULONG) Release() override
    {
        long count = m_refCount.fetch_sub(1, std::memory_order_acq_rel) - 1;
        if (count == 0)
            delete this;
        return static_cast<ULONG>(count);
    }

    IFACEMETHODIMP Next(ULONG celt, IExplorerCommand** pUICommand, ULONG* pceltFetched) override
    {
        if (!pUICommand) return E_POINTER;
        ULONG fetched = 0;
        constexpr size_t total = sizeof(g_subCommands) / sizeof(g_subCommands[0]);

        while (fetched < celt && m_index < total)
        {
            auto* cmd = new (std::nothrow) KadrPressSubCommand(g_subCommands[m_index]);
            if (!cmd)
            {
                for (ULONG j = 0; j < fetched; ++j)
                    pUICommand[j]->Release();
                if (pceltFetched) *pceltFetched = 0;
                return E_OUTOFMEMORY;
            }
            pUICommand[fetched] = cmd;
            ++fetched;
            ++m_index;
        }

        if (pceltFetched) *pceltFetched = fetched;
        return (fetched == celt) ? S_OK : S_FALSE;
    }

    IFACEMETHODIMP Skip(ULONG celt) override
    {
        constexpr size_t total = sizeof(g_subCommands) / sizeof(g_subCommands[0]);
        size_t remaining = (m_index < total) ? (total - m_index) : 0;
        if (celt > remaining)
        {
            m_index = total;
            return S_FALSE;
        }
        m_index += celt;
        return S_OK;
    }

    IFACEMETHODIMP Reset() override
    {
        m_index = 0;
        return S_OK;
    }

    IFACEMETHODIMP Clone(IEnumExplorerCommand** ppenum) override
    {
        if (!ppenum) return E_POINTER;
        auto* clone = new (std::nothrow) KadrPressEnumCommands();
        if (!clone) return E_OUTOFMEMORY;
        clone->m_index = m_index;
        *ppenum = clone;
        return S_OK;
    }

private:
    std::atomic<long> m_refCount;
    size_t m_index;
};

class KadrPressRootCommand final : public IExplorerCommand
{
public:
    KadrPressRootCommand() : m_refCount(1)
    {
        g_cDllRef.fetch_add(1, std::memory_order_relaxed);
    }

    ~KadrPressRootCommand()
    {
        g_cDllRef.fetch_sub(1, std::memory_order_relaxed);
    }

    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (riid == IID_IUnknown || riid == IID_IExplorerCommand)
        {
            *ppv = static_cast<IExplorerCommand*>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }

    IFACEMETHODIMP_(ULONG) AddRef() override
    {
        return static_cast<ULONG>(m_refCount.fetch_add(1, std::memory_order_relaxed) + 1);
    }

    IFACEMETHODIMP_(ULONG) Release() override
    {
        long count = m_refCount.fetch_sub(1, std::memory_order_acq_rel) - 1;
        if (count == 0)
            delete this;
        return static_cast<ULONG>(count);
    }

    IFACEMETHODIMP GetTitle(IShellItemArray*, LPWSTR* ppszName) override
    {
        return AllocCoTaskString(L"Сжать видео", ppszName);
    }

    IFACEMETHODIMP GetIcon(IShellItemArray*, LPWSTR* ppszIcon) override
    {
        std::wstring iconLoc = GetDllDirectory() + L"\\KadrPress.ico,0";
        return AllocCoTaskString(iconLoc, ppszIcon);
    }

    IFACEMETHODIMP GetToolTip(IShellItemArray*, LPWSTR* ppszInfotip) override
    {
        return AllocCoTaskString(L"Сжать видео через КадрПресс", ppszInfotip);
    }

    IFACEMETHODIMP GetCanonicalName(GUID* pguidCommandName) override
    {
        if (!pguidCommandName) return E_POINTER;
        *pguidCommandName = CLSID_KadrPressRootCommand;
        return S_OK;
    }

    IFACEMETHODIMP GetState(IShellItemArray*, BOOL, EXPCMDSTATE* pCmdState) override
    {
        if (!pCmdState) return E_POINTER;
        *pCmdState = ECS_ENABLED;
        return S_OK;
    }

    IFACEMETHODIMP Invoke(IShellItemArray* psiItemArray, IBindCtx*) override
    {
        return LaunchKadrPress(psiItemArray, L"");
    }

    IFACEMETHODIMP GetFlags(EXPCMDFLAGS* pFlags) override
    {
        if (!pFlags) return E_POINTER;
        *pFlags = ECF_HASSUBCOMMANDS;
        return S_OK;
    }

    IFACEMETHODIMP EnumSubCommands(IEnumExplorerCommand** ppEnum) override
    {
        if (!ppEnum) return E_POINTER;
        *ppEnum = new (std::nothrow) KadrPressEnumCommands();
        return (*ppEnum) ? S_OK : E_OUTOFMEMORY;
    }

private:
    std::atomic<long> m_refCount;
};

class KadrPressClassFactory final : public IClassFactory
{
public:
    KadrPressClassFactory() : m_refCount(1)
    {
        g_cDllRef.fetch_add(1, std::memory_order_relaxed);
    }

    ~KadrPressClassFactory()
    {
        g_cDllRef.fetch_sub(1, std::memory_order_relaxed);
    }

    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (riid == IID_IUnknown || riid == IID_IClassFactory)
        {
            *ppv = static_cast<IClassFactory*>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }

    IFACEMETHODIMP_(ULONG) AddRef() override
    {
        return static_cast<ULONG>(m_refCount.fetch_add(1, std::memory_order_relaxed) + 1);
    }

    IFACEMETHODIMP_(ULONG) Release() override
    {
        long count = m_refCount.fetch_sub(1, std::memory_order_acq_rel) - 1;
        if (count == 0)
            delete this;
        return static_cast<ULONG>(count);
    }

    IFACEMETHODIMP CreateInstance(IUnknown* pUnkOuter, REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (pUnkOuter != nullptr) return CLASS_E_NOAGGREGATION;

        auto* obj = new (std::nothrow) KadrPressRootCommand();
        if (!obj) return E_OUTOFMEMORY;
        HRESULT hr = obj->QueryInterface(riid, ppv);
        obj->Release();
        return hr;
    }

    IFACEMETHODIMP LockServer(BOOL fLock) override
    {
        if (fLock)
            g_cDllRef.fetch_add(1, std::memory_order_relaxed);
        else
            g_cDllRef.fetch_sub(1, std::memory_order_relaxed);
        return S_OK;
    }

private:
    std::atomic<long> m_refCount;
};

BOOL APIENTRY DllMain(HMODULE hModule, DWORD ul_reason_for_call, LPVOID)
{
    if (ul_reason_for_call == DLL_PROCESS_ATTACH)
    {
        g_hInst = hModule;
        DisableThreadLibraryCalls(hModule);
    }
    return TRUE;
}

STDAPI DllGetClassObject(REFCLSID rclsid, REFIID riid, void** ppv)
{
    if (!ppv) return E_POINTER;
    *ppv = nullptr;
    if (rclsid != CLSID_KadrPressRootCommand)
        return CLASS_E_CLASSNOTAVAILABLE;

    auto* factory = new (std::nothrow) KadrPressClassFactory();
    if (!factory) return E_OUTOFMEMORY;
    HRESULT hr = factory->QueryInterface(riid, ppv);
    factory->Release();
    return hr;
}

STDAPI DllCanUnloadNow(void)
{
    return (g_cDllRef.load(std::memory_order_relaxed) == 0) ? S_OK : S_FALSE;
}
