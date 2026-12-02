using System.Net.NetworkInformation;

namespace NetTracker
{
    /// <summary>
    /// Предоставляет функциональность для определения имен локальных сетевых адаптеров по внутренним IP-адресам.
    /// </summary>
    /// <remarks>
    /// Класс собирает данные об активных сетевых интерфейсах системы при инициализации (IP-адреса, шлюзы, локальные DNS).
    /// Это позволяет заменить безликое сообщение «Неизвестный домен (прямой IP)» на информативные метки 
    /// вида <c>LAN (vEthernet (WSL))</c> или <c>LAN (Ethernet 2)</c> для внутрисетевого трафика 
    /// (например, запросов к локальному роутеру, виртуальным машинам VMware, Docker или подсистеме WSL).
    /// </remarks>
    public static class LocalNetworkResolver
    {
        // Кэш: IP-адрес -> Имя адаптера
        private static readonly Dictionary<string, string> _localAdapters = new(StringComparer.OrdinalIgnoreCase);

        static LocalNetworkResolver()
        {
            try
            {
                foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
                {
                    // Игнорируем выключенные адаптеры и Loopback (для него у нас отдельная логика)
                    if (adapter.OperationalStatus != OperationalStatus.Up ||
                        adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    {
                        continue;
                    }

                    var props = adapter.GetIPProperties();

                    // Используем реальное имя адаптера (например: "vEthernet (WSL)", "Ethernet 2", "VMware Network Adapter VMnet8")
                    string adapterName = adapter.Name;

                    // Сохраняем IP-адреса, назначенные самому адаптеру
                    foreach (var ipInfo in props.UnicastAddresses)
                    {
                        _localAdapters[ipInfo.Address.ToString()] = adapterName;
                    }

                    // Сохраняем адреса шлюзов, связанных с этим адаптером (например, IP роутера)
                    foreach (var gateway in props.GatewayAddresses)
                    {
                        _localAdapters[gateway.Address.ToString()] = adapterName;
                    }

                    // Опционально: можно добавить адреса DNS-серверов этого адаптера
                    foreach (var dns in props.DnsAddresses)
                    {
                        // Сохраняем только локальные DNS (не 8.8.8.8)
                        if (!IpUtility.IsPublicIp(dns.ToString()))
                        {
                            _localAdapters[dns.ToString()] = adapterName;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Debug($"Ошибка при инициализации кэша сетевых адаптеров: {ex.Message}");
            }
        }

        /// <summary>
        /// Возвращает имя локальной сети/адаптера для указанного внутреннего IP-адреса.
        /// </summary>
        public static string GetAdapterName(string ip)
        {
            // Если IP найден в кэше адаптеров, возвращаем его имя в скобках
            if (_localAdapters.TryGetValue(ip, out string? adapterName))
            {
                return $"LAN ({adapterName})";
            }

            // Если IP локальный, но не привязан к конкретному известному нам адаптеру
            return "Локальная сеть (LAN)";
        }
    }
}
