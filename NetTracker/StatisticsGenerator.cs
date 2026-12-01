using System.Net;
using System.Text;

namespace NetTracker
{
    public static class StatisticsGenerator
    {
        // Порог, выше которого количество запросов считается "подозрительно частым"
        private const int AnomalyThreshold = 10;

        // Порог: сколько запросов в ОДНУ СЕКУНДУ считать аномальным всплеском
        private const int BurstThresholdPerSecond = 5;

        public static string? GenerateReport(IReadOnlyList<NetworkRecord>? records)
        {
            if (records == null || records.Count == 0)
                return null;

            var sb = new StringBuilder();
            sb.AppendLine();
            sb.AppendLine("=== СТАТИСТИКА СЕТЕВОЙ АКТИВНОСТИ ===");
            sb.AppendLine();
            sb.AppendLine($"Всего перехвачено соединений: {records.Count}");
            sb.AppendLine();

            // Предварительная фильтрация базовых групп для оптимизации
            var dnsRecords = records.Where(r => r.Domain != NetworkMonitor.UnknownDomainText).ToList();
            var publicIpRecords = records.Where(r => r.Domain == NetworkMonitor.UnknownDomainText && IsPublicIp(r.DestIp)).ToList();
            var loopbackRecords = records.Where(r => r.Domain != NetworkMonitor.UnknownDomainText && IsLoopbackIp(r.DestIp)).ToList();

            var section = 1;

            // --- БАЗОВАЯ СТАТИСТИКА ---
            AppendDnsSection(sb, dnsRecords, ref section);
            AppendDnsWithPortsSection(sb, dnsRecords, ref section);

            AppendPublicIpSection(sb, publicIpRecords, ref section);
            AppendPublicIpWithPortsSection(sb, publicIpRecords, ref section);

            AppendLoopbackSection(sb, loopbackRecords, ref section);
            AppendLoopbackWithPortsSection(sb, loopbackRecords, ref section);

            // --- АНОМАЛИИ И ВСПЛЕСКИ ---
            AppendFrequentDnsSection(sb, dnsRecords, ref section);
            AppendFrequentIpsSection(sb, publicIpRecords, ref section);

            AppendDnsBurstsSection(sb, dnsRecords, ref section);
            AppendIpBurstsSection(sb, publicIpRecords, ref section);

            return sb.ToString();
        }

        /// <summary>
        /// Упорядочивает коллекцию доменных имен по иерархии.
        /// </summary>
        /// <param name="domains">Коллекция уникальных доменных имен для сортировки.</param>
        /// <returns>Отсортированная последовательность доменных имен.</returns>
        /// <remarks>
        /// Сортировка выполняется сначала по домену второго уровня (SLD), затем по зоне (TLD), 
        /// и в последнюю очередь — по поддоменам. Это позволяет визуально сгруппировать родственные адреса.
        /// </remarks>
        private static IOrderedEnumerable<string> OrderDomains(IEnumerable<string> domains)
        {
            return domains
                .OrderBy(d => { var p = d.Split('.'); return p.Length >= 2 ? p[p.Length - 2] : d; })
                .ThenBy(d => { var p = d.Split('.'); return p.Length >= 2 ? p[p.Length - 1] : string.Empty; })
                .ThenBy(d => string.Join(".", d.Split('.').Reverse()));
        }

        /// <summary>
        /// Упорядочивает коллекцию IP-адресов.
        /// </summary>
        /// <param name="ips">Коллекция уникальных IP-адресов для сортировки.</param>
        /// <returns>Отсортированная последовательность IP-адресов.</returns>
        /// <remarks>
        /// IPv4-адреса сортируются математически (по значению октетов с добавлением ведущих нулей), 
        /// что позволяет точно сгруппировать адреса из одних подсетей. IPv6-адреса сортируются как строки.
        /// </remarks>
        private static IOrderedEnumerable<string> OrderIps(IEnumerable<string> ips)
        {
            return ips.OrderBy(ip =>
            {
                var p = ip.Split('.');
                return p.Length == 4 ? $"{p[0].PadLeft(3, '0')}.{p[1].PadLeft(3, '0')}.{p[2].PadLeft(3, '0')}.{p[3].PadLeft(3, '0')}" : ip;
            });
        }

        /// <summary>
        /// Извлекает уникальные комбинации портов и протоколов из указанной группы сетевых записей, 
        /// упорядочивает их (сначала по номеру порта, затем по имени протокола) и склеивает в единую строку.
        /// </summary>
        /// <param name="group">Группа сетевых записей, для которых необходимо получить список портов.</param>
        /// <returns>Строка с перечислением портов и протоколов через запятую (например, "80/TCP, 443/TCP, 53/UDP").</returns>
        private static string GetPortsString(IEnumerable<NetworkRecord> group)
        {
            return string.Join(", ", group
                .Select(x => new { x.DestPort, x.Protocol })
                .Distinct()
                .OrderBy(x => x.DestPort)
                .ThenBy(x => x.Protocol)
                .Select(x => $"{x.DestPort}/{x.Protocol}"));
        }

        /// <summary>
        /// Формирует и добавляет раздел отчета со списком уникальных разрешенных DNS-имен.
        /// </summary>
        /// <param name="sb">Объект StringBuilder, в который записывается отчет.</param>
        /// <param name="records">Отфильтрованный список записей, содержащих известные домены.</param>
        /// <param name="section">Текущий порядковый номер раздела (автоматически инкрементируется).</param>
        private static void AppendDnsSection(StringBuilder sb, List<NetworkRecord> records, ref int section)
        {
            var names = OrderDomains(records.Select(r => r.Domain).Distinct()).ToList();
            sb.AppendLine($"{section++}. Разрешенные DNS-имена:");
            sb.AppendLine(names.Count > 0 ? string.Join(", ", names) : "Нет данных");
            sb.AppendLine();
        }

        /// <summary>
        /// Формирует и добавляет раздел отчета со списком разрешенных DNS-имен, включая детализацию по портам и протоколам, 
        /// а также общую сводку используемых портов.
        /// </summary>
        /// <param name="sb">Объект StringBuilder, в который записывается отчет.</param>
        /// <param name="records">Отфильтрованный список записей, содержащих известные домены.</param>
        /// <param name="section">Текущий порядковый номер раздела.</param>
        private static void AppendDnsWithPortsSection(StringBuilder sb, List<NetworkRecord> records, ref int section)
        {
            var namesWithPorts = OrderDomains(records.Select(r => r.Domain).Distinct())
                .Select(d => $"{d}:({GetPortsString(records.Where(r => r.Domain == d))})")
                .ToList();

            sb.AppendLine($"{section++}. Разрешенные DNS-имена с указанием портов:");
            sb.AppendLine(namesWithPorts.Count > 0 ? string.Join(", ", namesWithPorts) : "Нет данных");
            if (namesWithPorts.Count > 0)
                sb.AppendLine($"Используемые порты: {GetPortsString(records)}");
            sb.AppendLine();
        }

        /// <summary>
        /// Формирует и добавляет раздел отчета со списком уникальных публичных IP-адресов, для которых не удалось определить DNS-имя.
        /// </summary>
        /// <param name="sb">Объект StringBuilder, в который записывается отчет.</param>
        /// <param name="records">Отфильтрованный список записей с прямыми обращениями к публичным IP.</param>
        /// <param name="section">Текущий порядковый номер раздела.</param>
        private static void AppendPublicIpSection(StringBuilder sb, List<NetworkRecord> records, ref int section)
        {
            var ips = OrderIps(records.Select(r => r.DestIp).Distinct()).ToList();
            sb.AppendLine($"{section++}. Публичные IP-адреса (без DNS):");
            sb.AppendLine(ips.Count > 0 ? string.Join(", ", ips) : "Нет данных");
            sb.AppendLine();
        }

        /// <summary>
        /// Формирует и добавляет раздел отчета со списком публичных IP-адресов с детализацией по используемым портам и протоколам.
        /// </summary>
        /// <param name="sb">Объект StringBuilder, в который записывается отчет.</param>
        /// <param name="records">Отфильтрованный список записей с прямыми обращениями к публичным IP.</param>
        /// <param name="section">Текущий порядковый номер раздела.</param>
        private static void AppendPublicIpWithPortsSection(StringBuilder sb, List<NetworkRecord> records, ref int section)
        {
            var ipsWithPorts = OrderIps(records.Select(r => r.DestIp).Distinct())
                .Select(ip => $"{ip}:({GetPortsString(records.Where(r => r.DestIp == ip))})")
                .ToList();

            sb.AppendLine($"{section++}. Публичные IP-адреса (без DNS с указанием портов):");
            sb.AppendLine(ipsWithPorts.Count > 0 ? string.Join(", ", ipsWithPorts) : "Нет данных");
            if (ipsWithPorts.Count > 0)
                sb.AppendLine($"Используемые порты: {GetPortsString(records)}");
            sb.AppendLine();
        }

        /// <summary>
        /// Формирует и добавляет раздел отчета с доменами, которые были перенаправлены на локальный интерфейс (Loopback).
        /// </summary>
        /// <param name="sb">Объект StringBuilder, в который записывается отчет.</param>
        /// <param name="records">Отфильтрованный список записей с адресами loopback.</param>
        /// <param name="section">Текущий порядковый номер раздела.</param>
        private static void AppendLoopbackSection(StringBuilder sb, List<NetworkRecord> records, ref int section)
        {
            var domains = OrderDomains(records.Select(r => r.Domain).Distinct()).ToList();
            sb.AppendLine($"{section++}. Домены, направленные на локальный интерфейс (Loopback):");
            sb.AppendLine(domains.Count > 0 ? string.Join(", ", domains) : "Нет данных");
            sb.AppendLine();
        }

        /// <summary>
        /// Формирует и добавляет раздел отчета с loopback-доменами, включая информацию об используемых портах и протоколах.
        /// </summary>
        /// <param name="sb">Объект StringBuilder, в который записывается отчет.</param>
        /// <param name="records">Отфильтрованный список записей с адресами loopback.</param>
        /// <param name="section">Текущий порядковый номер раздела.</param>
        private static void AppendLoopbackWithPortsSection(StringBuilder sb, List<NetworkRecord> records, ref int section)
        {
            var domainsWithPorts = OrderDomains(records.Select(r => r.Domain).Distinct())
                .Select(d => $"{d}:({GetPortsString(records.Where(r => r.Domain == d))})")
                .ToList();

            sb.AppendLine($"{section++}. Домены, направленные на локальный интерфейс (Loopback с указанием портов):");
            sb.AppendLine(domainsWithPorts.Count > 0 ? string.Join(", ", domainsWithPorts) : "Нет данных");
            if (domainsWithPorts.Count > 0)
                sb.AppendLine($"Используемые порты: {GetPortsString(records)}");
            sb.AppendLine();
        }

        /// <summary>
        /// Формирует и добавляет раздел отчета, выявляющий домены с аномально высоким общим числом обращений за сессию.
        /// </summary>
        /// <param name="sb">Объект StringBuilder, в который записывается отчет.</param>
        /// <param name="records">Отфильтрованный список записей, содержащих известные домены.</param>
        /// <param name="section">Текущий порядковый номер раздела.</param>
        private static void AppendFrequentDnsSection(StringBuilder sb, List<NetworkRecord> records, ref int section)
        {
            var anomalies = records.GroupBy(r => r.Domain)
                .Select(g => new { Domain = g.Key, Count = g.Count() })
                .Where(x => x.Count >= AnomalyThreshold)
                .OrderByDescending(x => x.Count).ToList();

            sb.AppendLine($"{section++}. Частые обращения к DNS (>= {AnomalyThreshold} раз):");
            if (anomalies.Count > 0)
                foreach (var item in anomalies) sb.AppendLine($"- {item.Domain}: {item.Count} обращений");
            else sb.AppendLine("Аномалий не выявлено.");
            sb.AppendLine();
        }

        /// <summary>
        /// Формирует и добавляет раздел отчета, выявляющий публичные IP-адреса с аномально высоким общим числом обращений.
        /// </summary>
        /// <param name="sb">Объект StringBuilder, в который записывается отчет.</param>
        /// <param name="records">Отфильтрованный список записей с прямыми обращениями к публичным IP.</param>
        /// <param name="section">Текущий порядковый номер раздела.</param>
        private static void AppendFrequentIpsSection(StringBuilder sb, List<NetworkRecord> records, ref int section)
        {
            var anomalies = records.GroupBy(r => r.DestIp)
                .Select(g => new { Ip = g.Key, Count = g.Count() })
                .Where(x => x.Count >= AnomalyThreshold)
                .OrderByDescending(x => x.Count).ToList();

            sb.AppendLine($"{section++}. Частые обращения к прямым публичным IP (>= {AnomalyThreshold} раз):");
            if (anomalies.Count > 0)
                foreach (var item in anomalies) sb.AppendLine($"- {item.Ip}: {item.Count} обращений");
            else sb.AppendLine("Аномалий не выявлено.");
            sb.AppendLine();
        }

        /// <summary>
        /// Формирует и добавляет раздел отчета, выявляющий кратковременные аномальные всплески активности (высокое число запросов в секунду) к DNS-именам.
        /// </summary>
        /// <param name="sb">Объект StringBuilder, в который записывается отчет.</param>
        /// <param name="records">Отфильтрованный список записей, содержащих известные домены.</param>
        /// <param name="section">Текущий порядковый номер раздела.</param>
        private static void AppendDnsBurstsSection(StringBuilder sb, List<NetworkRecord> records, ref int section)
        {
            var bursts = records.GroupBy(r => new { r.Domain, Time = new DateTime(r.TimeStamp.Year, r.TimeStamp.Month, r.TimeStamp.Day, r.TimeStamp.Hour, r.TimeStamp.Minute, r.TimeStamp.Second) })
                .Select(g => new { g.Key.Domain, g.Key.Time, Count = g.Count() })
                .Where(x => x.Count >= BurstThresholdPerSecond)
                .OrderByDescending(x => x.Count).ToList();

            sb.AppendLine($"{section++}. Аномальные всплески к DNS (>= {BurstThresholdPerSecond} запросов в секунду):");
            if (bursts.Count > 0)
                foreach (var item in bursts.Take(20)) sb.AppendLine($"- {item.Domain}: {item.Count} обращений за 1 сек ({item.Time:HH:mm:ss})");
            else sb.AppendLine("Всплесков не выявлено.");
            sb.AppendLine();
        }

        /// <summary>
        /// Формирует и добавляет раздел отчета, выявляющий кратковременные аномальные всплески активности (высокое число запросов в секунду) к прямым публичным IP.
        /// </summary>
        /// <param name="sb">Объект StringBuilder, в который записывается отчет.</param>
        /// <param name="records">Отфильтрованный список записей с прямыми обращениями к публичным IP.</param>
        /// <param name="section">Текущий порядковый номер раздела.</param>
        private static void AppendIpBurstsSection(StringBuilder sb, List<NetworkRecord> records, ref int section)
        {
            var bursts = records.GroupBy(r => new { r.DestIp, Time = new DateTime(r.TimeStamp.Year, r.TimeStamp.Month, r.TimeStamp.Day, r.TimeStamp.Hour, r.TimeStamp.Minute, r.TimeStamp.Second) })
                .Select(g => new { g.Key.DestIp, g.Key.Time, Count = g.Count() })
                .Where(x => x.Count >= BurstThresholdPerSecond)
                .OrderByDescending(x => x.Count).ToList();

            sb.AppendLine($"{section++}. Аномальные всплески к прямым публичным IP (>= {BurstThresholdPerSecond} запросов в секунду):");
            if (bursts.Count > 0)
                foreach (var item in bursts.Take(20)) sb.AppendLine($"- {item.DestIp}: {item.Count} обращений за 1 сек ({item.Time:HH:mm:ss})");
            else sb.AppendLine("Всплесков не выявлено.");
        }

        /// <summary>
        /// Проверяет, является ли указанный IP-адрес адресом локального интерфейса (Loopback).
        /// </summary>
        /// <param name="ipString">Строковое представление IP-адреса для проверки (например, "127.0.0.1" или "::1").</param>
        /// <returns>Принадлежит указанный IP-адрес адрес loopback-интерфейсу.</returns>
        private static bool IsLoopbackIp(string ipString)
        {
            return ipString == "127.0.0.1" || ipString == "::1";
        }

        /// <summary>
        /// Проверяет, является ли указанный IP-адрес публичным (глобально маршрутизируемым в интернете).
        /// </summary>
        /// <param name="ipString">Строковое представление IP-адреса для проверки.</param>
        /// <returns><c>IP-адрес является публичным.</returns>
        /// <remarks>
        /// Исключает частные подсети (RFC 1918), loopback, link-local (APIPA), CGNAT и другие зарезервированные диапазоны.
        /// </remarks>
        private static bool IsPublicIp(string ipString)
        {
            if (!IPAddress.TryParse(ipString, out var ip))
            {
                return false;
            }

            byte[] bytes = ip.GetAddressBytes();
            if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            {
                // Loopback
                if (bytes[0] == 127) return false; // 127.0.0.0/8

                // IPv4 приватные диапазоны:
                if (bytes[0] == 10) return false; // 10.0.0.0/8
                if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return false; // 172.16.0.0/12
                if (bytes[0] == 192 && bytes[1] == 168) return false; // 192.168.0.0/16
                
                // Link-local адреса (RFC 3927, APIPA) — используются, когда DHCP не ответил.
                if (bytes[0] == 169 && bytes[1] == 254) return false; // 169.254.0.0/16

                // Cпециальный блок CGNAT из RFC 6598 — «Shared Address Space» (CGNAT, RFC 6598)
                // Используется провайдерами для NAT между абонентами и внешней сетью (carrier-grade NAT),
                // когда публичных IPv4 не хватает.
                if (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127) return false; // 100.64.0.0/10
            }
            else if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
            {
                // Упрощенная проверка IPv6: отсекаем Loopback (::1), Link-local (fe80::/10), Unique Local (fc00::/7)
                if (IPAddress.IsLoopback(ip)) return false;
                if (bytes[0] == 0xfe && (bytes[1] & 0xc0) == 0x80) return false;
                if ((bytes[0] & 0xfe) == 0xfc) return false;
            }

            return true;
        }
    }
}
