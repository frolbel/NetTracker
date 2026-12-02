using System.Net;

namespace NetTracker
{
    /// <summary>
    /// Предоставляет вспомогательные методы для работы с IP-адресами и их классификации.
    /// </summary>
    public static class IpUtility
    {
        /// <summary>
        /// Определяет, является ли указанный IP-адрес публичным (маршрутизируемым в интернете).
        /// </summary>
        /// <param name="ipAddress">Строковое представление IP-адреса.</param>
        /// <returns>
        /// <c>true</c>, если IP-адрес публичный; 
        /// <c>false</c>, если это локальный, loopback, multicast или некорректный адрес.
        /// </returns>
        /// <remarks>
        /// Исключает частные подсети (RFC 1918), loopback, link-local (APIPA), CGNAT и другие зарезервированные диапазоны.
        /// </remarks>
        public static bool IsPublicIp(string ipAddress)
        {
            if (!IPAddress.TryParse(ipAddress, out IPAddress? ip))
                return false;

            var bytes = ip.GetAddressBytes();

            if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            {
                // IPv4 Loopback (127.0.0.0/8)
                if (bytes[0] == 127) return false;
                
                // IPv4 Local (10.0.0.0/8)
                // IPv4 приватного диапазона
                if (bytes[0] == 10) return false;
                
                // IPv4 Local (172.16.0.0/12)
                // IPv4 приватного диапазона
                if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return false;
                
                // IPv4 Local (192.168.0.0/16)
                // IPv4 приватного диапазона
                if (bytes[0] == 192 && bytes[1] == 168) return false;
                
                // IPv4 Link-local (169.254.0.0/16)
                // Link-local адреса (RFC 3927, APIPA) — используются, когда DHCP не ответил.
                if (bytes[0] == 169 && bytes[1] == 254) return false;
                
                // IPv4 CGNAT (100.64.0.0/10)
                // Cпециальный блок CGNAT из RFC 6598 — «Shared Address Space» (CGNAT, RFC 6598)
                // Используется провайдерами для NAT между абонентами и 
                // внешней сетью (carrier-grade NAT), когда публичных IPv4 не хватает.
                if (bytes[0] == 100 && (bytes[1] >= 64 && bytes[1] <= 127)) return false;
            }
            else if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
            {
                // IPv6 Loopback (::1)
                if (IPAddress.IsLoopback(ip)) return false;
                
                // IPv6 Link-local (fe80::/10)
                if (bytes[0] == 0xfe && (bytes[1] & 0xc0) == 0x80) return false;
                
                // IPv6 Unique Local Address - ULA (fc00::/7)
                if ((bytes[0] & 0xfe) == 0xfc) return false;
                
                // IPv4-mapped IPv6 (::ffff:x.x.x.x) - они уже должны быть отфильтрованы, но на всякий случай
                if (ip.IsIPv4MappedToIPv6) return IsPublicIp(ip.MapToIPv4().ToString());
            }

            return true;
        }

        /// <summary>
        /// Определяет, является ли указанный IP-адрес адресом петлевого интерфейса (Loopback).
        /// </summary>
        /// <param name="ipAddress">Строковое представление IP-адреса.</param>
        /// <returns>Адрес относится к диапазону 127.x.x.x или ::1.</returns>
        public static bool IsLoopbackIp(string ipAddress)
        {
            return IPAddress.TryParse(ipAddress, out IPAddress? ip) && IPAddress.IsLoopback(ip);
        }
    }
}
