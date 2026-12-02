using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;
using System.Collections.Concurrent;
using System.Net;

namespace NetTracker
{
    /// <summary>
    /// Описание мониторинга сетевой активности (TCP/IP) и DNS-запросов заданных процессов.
    /// </summary>
    /// <remarks>
    /// Использует ETW (Event Tracing for Windows) для захвата событий ядра в реальном времени.
    /// Реализует IDisposable для гарантированного освобождения системных сессий ETW.
    /// </remarks>
    public class NetworkMonitor : IDisposable
    {
        /// <summary>
        /// Системное имя ETW-провайдера, отвечающего за службу DNS-клиента Windows.
        /// </summary>
        /// <remarks>
        /// Используется для перехвата "живых" результатов резолвинга DNS-имен.
        /// </remarks>
        public const string DnsProviderName = "Microsoft-Windows-DNS-Client";

        /// <summary>
        /// Cобытие обрабатываемое провайдером "Microsoft-Windows-DNS-Client" о каждом завершении поиска DNS-имени.
        /// </summary>
        public const string DnsProviderEventName = "DnsQuery/Stop";

        /// <summary>
        /// Глобальное уникальное имя сессии ETW на уровне операционной системы Windows.
        /// </summary>
        /// <remarks>
        /// Используется для создания новой сессии и поиска зависших (stale) старых сессий.
        /// </remarks>
        public const string SessionName = "frolbel.NetTracker.Session";

        /// <summary>        
        /// Текст, который отображается, если для перехваченного IP-адреса 
        /// не было найдено соответствующего DNS-запроса.
        /// </summary>        
        public const string UnknownDomainText = "Неизвестный домен (прямой IP)";

        /// <summary>
        /// Коллекция имен процессов (без расширения .exe), сетевую активность которых необходимо отслеживать.
        /// </summary>
        /// <remarks>
        /// Использование HashSet обеспечивает максимально быструю фильтрацию (O(1)) при обработке событий.
        /// </remarks>
        private readonly HashSet<string> _targetProcesses;

        /// <summary>
        /// Хронологический список перехваченных соединений.
        /// </summary>
        /// <remarks>
        /// Заполняется только если _capturedRecords != null.
        /// </remarks>
        private readonly IList<NetworkRecord>? _capturedRecords;

        /// <summary>
        /// Словарь для хранения связок: [IP-адрес] -> [Настоящее DNS имя]
        /// </summary>
        private readonly ConcurrentDictionary<string, string> _ipToDomainMap;

        /// <summary>
        /// Экземпляр системной сессии трассировки событий (ETW).
        /// </summary>
        /// <remarks>
        /// Управляет жизненным циклом перехвата трафика и маршрутизацией событий.
        /// </remarks>
        private TraceEventSession? _session;

        /// <summary>
        /// Возвращает текущий кэш разрешенных DNS-имен (IP -> Домен).
        /// </summary>
        public IReadOnlyDictionary<string, string> DnsCache => _ipToDomainMap;

        /// <summary>
        /// Инициализирует новый экземпляр класса <see cref="NetworkMonitor"/>.
        /// </summary>
        /// <param name="targetProcesses">Коллекция имен процессов (без .exe) для фильтрации трафика.</param>
        /// <param name="capturedRecords">Хронологический список перехваченных соединений.</param>
        public NetworkMonitor(HashSet<string> targetProcesses, IList<NetworkRecord>? capturedRecords)
        {
            _session = null;
            _targetProcesses = targetProcesses;
            _capturedRecords = capturedRecords;
            _ipToDomainMap = new ConcurrentDictionary<string, string>();
            CleanupStaleSessions();
        }

        /// <summary>
        /// Запускает сессию ETW и начинает перехват пакетов.
        /// </summary>
        /// <remarks>
        /// ВНИМАНИЕ: Это блокирующий вызов. Выполнение кода остановится здесь, 
        /// пока не будет вызван метод Stop() из другого потока или обработчика событий (например, Ctrl+C).
        /// </remarks>
        public void Start()
        {
            _session = new TraceEventSession(SessionName);

            // 1. Включаем провайдеры (ВАЖНО: Kernel-провайдер должен включаться самым первым!)
            _session.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP);
            _session.EnableProvider(DnsProviderName);

            // 2. Настраиваем парсеры и обработчики событий
            SetupDnsProvider();
            SetupTcpIpProvider();

            // 3. Запускаем блокирующий цикл обработки
            _session.Source.Process();
        }

        /// <summary>
        /// Останавливает обработку событий ETW и освобождает связанную сессию ядра.
        /// </summary>
        /// <remarks>
        /// После вызова этого метода метод Start() завершит свою работу и вернет управление.
        /// </remarks>
        public void Stop()
        {
            if (_session != null)
            {
                _session.Source.StopProcessing();
                _session.Dispose();
                _session = null;
            }
        }

        /// <summary>
        /// Выполняет освобождение ресурсов.
        /// </summary>
        /// <remarks>
        /// Эквивалентно вызову метода Stop().
        /// </remarks>
        public void Dispose() 
        { 
            Stop(); 
        }

        /// <summary>
        /// Настраивает динамический парсер для перехвата ответов системного DNS-клиента.
        /// </summary>
        /// <remarks>
        /// Сопоставляет полученные IPv4-адреса с запрошенными доменными именами.
        /// </remarks>
        private void SetupDnsProvider()
        {
            var dynamicParser = _session!.Source.Dynamic;

            // Обработчик всех динамических событий (в т.ч. DNS)
            dynamicParser.All += data =>
            {
                // Оставить только проверку провайдера:  data.ProviderName != "Microsoft-Windows-DNS-Client"
                // и data.EventName != "DnsQuery/Stop"
                if (data.ProviderName != DnsProviderName && data.EventName != DnsProviderEventName)
                {
                    return;
                }
                                
                var queryName = data.PayloadByName("QueryName") as string;
                var queryResults = data.PayloadByName("QueryResults") as string;

                // Игнорируем пустые или неполные события (шум ETW)
                if (string.IsNullOrEmpty(queryName) || string.IsNullOrEmpty(queryResults)) return;

                // Логируем все события DNS для анализа
                AppLogger.Trace($"[DNS Raw] {queryName} -> {queryResults}");

                // Разбиваем результаты по ';'
                var parts = queryResults.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                bool hasValidIp = false;

                foreach (var part in parts)
                {
                    // Игнорируем CNAME (type: 5), SOA (type: 6) и прочие мета-записи
                    if (part.StartsWith("type:", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (IPAddress.TryParse(part, out IPAddress? ipAddress))
                    {
                        // Обработка IPv4-mapped IPv6 (например, ::ffff:47.246.133.204)
                        if (ipAddress.IsIPv4MappedToIPv6)
                        {
                            ipAddress = ipAddress.MapToIPv4();
                        }

                        string cleanIp = ipAddress.ToString();

                        // Добавляем в кэш
                        if (_ipToDomainMap.TryAdd(cleanIp, queryName))
                        {
                            hasValidIp = true;
                            AppLogger.Trace($"[DNS] {queryName} -> {cleanIp}");
                        }
                    }
                }

                if (hasValidIp)
                {
                    AppLogger.Debug($"[DNS] Успешно разрешен домен: {queryName}");
                }
            };
        }

        /// <summary>
        /// Настраивает подписку на события сетевой активности (TCP и UDP для IPv4/IPv6) от ядра операционной системы.
        /// </summary>
        private void SetupTcpIpProvider()
        {
            var kernelParser = _session!.Source.Kernel;

            // --- TCP IPv4 ---
            kernelParser.TcpIpConnect += data =>
            {
                AppLogger.Trace($"[ETW Сырые данные] TCP v4 Connect: Процесс='{data.ProcessName}' (PID={data.ProcessID}), IP={data.daddr}, Порт={data.dport}");
                ProcessNetworkEvent(data.ProcessName, data.TimeStamp, data.daddr.ToString(), data.dport, NetworkRecord.ProtocolTcp);
            };

            // --- TCP IPv6 ---
            kernelParser.TcpIpConnectIPV6 += data =>
            {
                AppLogger.Trace($"[ETW Сырые данные] TCP v6 Connect: Процесс='{data.ProcessName}' (PID={data.ProcessID}), IP={data.daddr}, Порт={data.dport}");
                ProcessNetworkEvent(data.ProcessName, data.TimeStamp, data.daddr.ToString(), data.dport, NetworkRecord.ProtocolTcp);
            };

            // --- UDP IPv4 ---
            kernelParser.UdpIpSend += data =>
            {
                AppLogger.Trace($"[ETW Сырые данные] UDP v4 Send: Процесс='{data.ProcessName}' (PID={data.ProcessID}), IP={data.daddr}, Порт={data.dport}");
                ProcessNetworkEvent(data.ProcessName, data.TimeStamp, data.daddr.ToString(), data.dport, NetworkRecord.ProtocolUdp);
            };

            // --- UDP IPv6 ---
            kernelParser.UdpIpSendIPV6 += data =>
            {
                AppLogger.Trace($"[ETW Сырые данные] UDP v6 Send: Процесс='{data.ProcessName}' (PID={data.ProcessID}), IP={data.daddr}, Порт={data.dport}");
                ProcessNetworkEvent(data.ProcessName, data.TimeStamp, data.daddr.ToString(), data.dport, NetworkRecord.ProtocolUdp);
            };
        }

        /// <summary>
        /// Обрабатывает единичное событие сетевой активности, проверяет принадлежность к целевому процессу и регистрирует запись.
        /// </summary>
        private void ProcessNetworkEvent(string processName, DateTime timeStamp, string destIp, int destPort, string protocol)
        {
            if (string.IsNullOrEmpty(processName) || !_targetProcesses.Contains(processName))
            {
                return;
            }

            AppLogger.Debug($"[Перехват] Процесс '{processName}' инициировал соединение {destIp}:{destPort} по протоколу {protocol}");

            if (!_ipToDomainMap.TryGetValue(destIp, out string? domain))
            {
                // Пытаемся распарсить IP, чтобы определить его принадлежность (Loopback/LAN/Internet)
                if (IPAddress.TryParse(destIp, out var ip))
                {
                    if (IPAddress.IsLoopback(ip))
                    {
                        domain = "localhost";
                    }
                    else if (!IpUtility.IsPublicIp(destIp))
                    {
                        domain = LocalNetworkResolver.GetAdapterName(destIp);
                    }
                    else
                    {
                        domain = UnknownDomainText;
                        // Логируем отсутствие домена только для внешних адресов, чтобы не спамить лог
                        AppLogger.Debug($"[Кэш] Домен не найден для IP: {destIp}");
                    }
                }
                else
                {
                    domain = UnknownDomainText;
                    AppLogger.Debug($"[Кэш] Невалидный IP-адрес: {destIp}");
                }
            }

            AppLogger.Capture(OutputFormatter.FormatRecord(timeStamp, destIp, destPort, protocol, domain));

            if (_capturedRecords != null)
            {
                _capturedRecords.Add(new NetworkRecord(timeStamp, destIp, destPort, protocol, domain));
            }
        }

        /// <summary>
        /// Очистка старых сессий, если они остались.
        /// </summary>
        /// <remarks>
        /// Очищает зависшие сессии ETW с именем <see cref="SessionName"/>, 
        /// которые могли остаться после некорректного закрытия программы в прошлом.
        /// </remarks>
        private static void CleanupStaleSessions()
        {
            foreach (var activeSession in TraceEventSession.GetActiveSessionNames())
            {
                if (activeSession == SessionName)
                {
                    var staleSession = new TraceEventSession(SessionName);
                    staleSession.Dispose();
                }
            }
        }
    }
}
