#define UNICODE
#define _UNICODE
#include <windows.h>
#include <atlbase.h>
#include <atlstr.h>
#include <cstdio>
#include <initializer_list>

static_assert(sizeof(void *) == 4, "Classic eNSP uses the x86 ABI");

namespace
{
    void trace(const wchar_t *op, const wchar_t *name, HRESULT hr)
    {
        wchar_t file[MAX_PATH];
        DWORD n = GetEnvironmentVariableW(L"LOCALAPPDATA", file, MAX_PATH);
        if (!n || n >= MAX_PATH || wcscat_s(file, L"\\eNSP-Bridge\\bridge.log"))
            return;
        FILE *f = _wfsopen(file, L"a, ccs=UTF-8", _SH_DENYNO);
        if (f)
        {
            SYSTEMTIME t;
            GetLocalTime(&t);
            fwprintf(f, L"%02u:%02u:%02u [%lu] %s %s 0x%08lX\n",
                     t.wHour, t.wMinute, t.wSecond, GetCurrentProcessId(), op, name, hr);
            fclose(f);
        }
    }

    // Each caller can be on a different eNSP worker thread. Keep COM pointers local.
    class Apartment
    {
        HRESULT hr = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);

    public:
        ~Apartment()
        {
            if (SUCCEEDED(hr))
                CoUninitialize();
        }
    };

    using Dispatch = CComPtr<IDispatch>;

    HRESULT connect(Dispatch &box)
    {
        return box.CoCreateInstance(L"VirtualBox.VirtualBox", nullptr, CLSCTX_LOCAL_SERVER);
    }

    HRESULT lookup(Dispatch &source, LPCOLESTR method, LPCWSTR name, Dispatch &result)
    {
        CComVariant key(name), obj;
        HRESULT hr = source.Invoke1(method, &key, &obj);
        if (FAILED(hr))
            return hr;
        if (obj.vt != VT_DISPATCH || !obj.pdispVal)
            return E_NOINTERFACE;
        result = obj.pdispVal;
        return S_OK;
    }

    HRESULT check(LPCWSTR name, LPCWSTR snapshot, LONG *detail)
    {
        Apartment apt;
        Dispatch box, machine, snap;
        HRESULT hr = connect(box);
        LONG code = -2;
        if (SUCCEEDED(hr))
        {
            code = -3;
            hr = lookup(box, L"FindMachine", name, machine);
        }
        if (SUCCEEDED(hr) && snapshot)
        {
            code = -4;
            hr = lookup(machine, L"FindSnapshot", snapshot, snap);
            if (SUCCEEDED(hr) && detail)
            {
                code = -5;
                CComVariant parent;
                hr = snap.GetPropertyByName(L"Machine", &parent);
                if (SUCCEEDED(hr) && (parent.vt != VT_DISPATCH || !parent.pdispVal))
                    hr = E_FAIL;
            }
        }
        if (detail)
            *detail = FAILED(hr) ? code : 0;
        trace(snapshot ? L"FindSnapshot" : L"FindMachine", name, hr);
        return hr;
    }

    // The seven entries belong to Huawei's wrapper. Its CStringW arguments are
    // passed by value. VirtualBox's public Automation interface is resolved by name.
    class Bridge
    {
    public:
        virtual ~Bridge() = default;
        virtual HRESULT checkClone(CStringW base, CStringW snapshot, LONG *detail)
        {
            return check(base, snapshot, detail);
        }
        virtual void cleanup()
        {
            // eNSP already retires individual clones through VBoxManage on stop.
            // Never sweep unrelated machines by matching a name prefix.
            trace(L"Cleanup", L"skip global sweep", S_FALSE);
        }
        virtual HRESULT remove(CStringW name)
        {
            trace(L"Remove", name, E_ACCESSDENIED);
            return E_ACCESSDENIED;
        }
        virtual HRESULT findMachine(CStringW name)
        {
            return check(name, nullptr, nullptr);
        }
        virtual HRESULT findSnapshot(CStringW base, CStringW snapshot)
        {
            return check(base, snapshot, nullptr);
        }
        virtual HRESULT registerMachine(CStringW path)
        {
            Apartment apt;
            Dispatch box;
            HRESULT hr = connect(box);
            CComVariant settings(path.GetString()), password(L""), machine;
            if (SUCCEEDED(hr))
                hr = box.Invoke2(L"OpenMachine", &settings, &password, &machine);
            if (SUCCEEDED(hr))
                hr = box.Invoke1(L"RegisterMachine", &machine);
            trace(L"RegisterMachine", path, hr);
            return hr;
        }
    };
    Bridge bridge;
}

extern "C" Bridge *__stdcall GetVBoxInstance()
{
    trace(L"Open", L"eNSP Bridge", S_OK);
    return &bridge;
}

extern "C" void __stdcall DelVBoxInstance() {}

#ifdef BRIDGE_TEST
int wmain()
{
    LONG detail = 0;
    auto api = GetVBoxInstance();
    for (auto name : {L"AR_Base", L"WLAN_AC_Base", L"WLAN_AP_Base", L"WLAN_AD_Base", L"WLAN_SAP_Base"})
    {
        CStringW snapshot(name);
        snapshot += L"_Link";
        HRESULT hr = api->checkClone(name, snapshot, &detail);
        wprintf(L"%s 0x%08lX %ld\n", name, hr, detail);
        if (FAILED(hr) || detail)
            return 1;
    }
    if (SUCCEEDED(api->checkClone(L"AR_Base", L"missing-bridge-snapshot", &detail)) || detail != -4)
        return 2;
    if (SUCCEEDED(api->checkClone(L"absent-bridge-vm", L"missing", &detail)) || detail != -3)
        return 3;
    DelVBoxInstance();
    return 0;
}
#endif
