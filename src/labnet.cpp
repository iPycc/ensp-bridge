#define WIN32_LEAN_AND_MEAN
#include <winsock2.h>
#include <ws2tcpip.h>
#include <mstcpip.h>
#include <iphlpapi.h>
#include <wininet.h>
#include <cwchar>
#include <memory>

namespace
{
    bool labAddress(in_addr peer, in_addr &address, DWORD &index)
    {
        ULONG size = 0;
        constexpr ULONG flags = GAA_FLAG_SKIP_ANYCAST | GAA_FLAG_SKIP_MULTICAST | GAA_FLAG_SKIP_DNS_SERVER;
        if (GetAdaptersAddresses(AF_INET, flags, nullptr, nullptr, &size) != ERROR_BUFFER_OVERFLOW)
            return false;
        std::unique_ptr<BYTE[]> storage(new (std::nothrow) BYTE[size]);
        if (!storage)
            return false;
        auto list = reinterpret_cast<IP_ADAPTER_ADDRESSES *>(storage.get());
        if (GetAdaptersAddresses(AF_INET, flags, nullptr, list, &size) != NO_ERROR)
            return false;
        for (auto a = list; a; a = a->Next)
        {
            if (a->OperStatus != IfOperStatusUp || !a->Description ||
                wcscmp(a->Description, L"VirtualBox Host-Only Ethernet Adapter") != 0)
                continue;
            for (auto ip = a->FirstUnicastAddress; ip; ip = ip->Next)
            {
                const auto &host = *reinterpret_cast<const sockaddr_in *>(ip->Address.lpSockaddr);
                if (ip->OnLinkPrefixLength != 24 ||
                    ((host.sin_addr.s_addr ^ peer.s_addr) & htonl(0xffffff00)))
                    continue;
                address = host.sin_addr;
                index = htonl(a->IfIndex);
                return true;
            }
        }
        return false;
    }

    // A slow guest can leave its first SYN unanswered. Windows can then select
    // a different route before the eNSP console or config service is listening.
    bool useLabInterface(SOCKET s, const sockaddr_in &peer)
    {
        if (peer.sin_port != htons(40000) && peer.sin_port != htons(56789))
            return false;
        DWORD index;
        in_addr address;
        if (!labAddress(peer.sin_addr, address, index))
            return false;
        setsockopt(s, IPPROTO_IP, IP_UNICAST_IF, reinterpret_cast<const char *>(&index), sizeof(index));
        sockaddr_in local{};
        int len = sizeof(local);
        if (getsockname(s, reinterpret_cast<sockaddr *>(&local), &len) == SOCKET_ERROR)
        {
            local.sin_family = AF_INET;
            local.sin_addr = address;
            bind(s, reinterpret_cast<sockaddr *>(&local), sizeof(local));
        }
        return true;
    }
}

extern "C" int WSAAPI LabConnect(SOCKET s, const sockaddr *peer, int len)
{
    const auto *address = reinterpret_cast<const sockaddr_in *>(peer);
    const bool terminal = peer && len >= static_cast<int>(sizeof(sockaddr_in)) &&
                          peer->sa_family == AF_INET && useLabInterface(s, *address) && address->sin_port == htons(40000);
    const int result = connect(s, peer, len);
    if (result == 0 && terminal)
    {
        // CTunnel already sets TCP_NODELAY. A delayed ACK can still stall the guest's next echo.
        TCP_ACK_FREQUENCY_PARAMETERS ack{1};
        DWORD bytes = 0;
        WSAIoctl(s, SIO_TCP_SET_ACK_FREQUENCY, &ack, sizeof(ack), nullptr, 0, &bytes, nullptr, nullptr);
    }
    return result;
}

// Passive FTP lets the client open the data connection to the simulated device.
extern "C" HINTERNET WINAPI LabInternetConnect(HINTERNET session, LPCWSTR host, INTERNET_PORT port,
                                               LPCWSTR user, LPCWSTR password, DWORD service, DWORD flags, DWORD_PTR context)
{
    DWORD index;
    in_addr peer, address;
    if (service == INTERNET_SERVICE_FTP && host && InetPtonW(AF_INET, host, &peer) == 1 &&
        labAddress(peer, address, index))
        flags |= INTERNET_FLAG_PASSIVE;
    return InternetConnectW(session, host, port, user, password, service, flags, context);
}
