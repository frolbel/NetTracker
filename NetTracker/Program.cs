using Microsoft.Diagnostics.Tracing.Session;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading;

namespace NetTracker
{
    internal class Program
    {
        /// <summary>
        /// Точка входа.
        /// </summary>
        /// <param name="args">Аргументы запуска утилиты.</param>
        static int Main(string[] args)
        {
            // 1. Парсим все аргументы в единый объект настроек
            var options = CommandLineParser.Parse(args);

            // 5. РЕЖИМ ПОВЕРХ ОКНА
            // Если запрошен режим "поверх всех окон"
            // (например, через ярлык, Win+R или при UAC-перезапуске в новом окне)
            // Игнорировать если утилита запущена из существующей оболочки.
            options.RequestTopMost = options.RequestTopMost && !ConsoleHelper.IsLaunchedFromShell();
            if (options.RequestTopMost)
            {
                ConsoleHelper.MakeTopMost();
                AppLogger.Info("Окно консоли закреплено поверх остальных.");
            }

            // 2 ОФФЛАЙН РЕЖИМ: Если указан файл для импорта, ETW мониторинг не запускаем
            if (!string.IsNullOrWhiteSpace(options.InPath))
            {
                try 
                {
                    AppLogger.Info($"[Импорт] Загрузка данных из {options.InPath}...");
                    var records = DataImporter.Import(options.InPath);
                    AppLogger.Info($"[Импорт] Загружено записей: {records.Count}\n");

                    // Выводим данные на экран (формат совпадает с реал-тайм мониторингом)
                    DataExporter.Output(records, str => AppLogger.Capture(str));

                    if (!string.IsNullOrWhiteSpace(options.OutPath))
                    {
                        DataExporter.Export(records, options.OutPath, options.OutType);
                    }

                    // Обработка статистики
                    if (options.PrintStatsToConsole || !string.IsNullOrEmpty(options.StatsPath))
                    {
                        OutputStatistics(records, options.PrintStatsToConsole, options.StatsPath);
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"\n[Ошибка импорта] {ex.Message}");
                }

                ConsoleHelper.WaitForKeysBeforeExit();

                // Возвращаем консоле стандартный Z-порядок, если мы его меняли
                if (options.RequestTopMost)
                {
                    ConsoleHelper.RestoreWindowOrder();
                }

                return ExitCode.Success;
            }

            // 3. Проверка и обработка прав администратора.
            if (!TraceEventSession.IsElevated() ?? false)
            {
                return HandleElevation(args, options.RequestElevation);
            }

            // 4. Определение целевых процессов для мониторинга (Через аргументы или интерактивно)
            if (options.TargetProcesses.Count == 0)
            {
                var processes = GetTargetProcesses();
                if (processes.Count == 0)
                {
                    AppLogger.Error("[Ошибка] Не удалось распознать имена процессов.");
                    ConsoleHelper.WaitForKeysBeforeExit();
                    return ExitCode.BadArguments;
                }
                
                options.TargetProcesses.UnionWith(processes);
            }

            // 5. Определение необходимости захват пакетов в память

            // Предположение того, что не надо включать захват пакетов в память
            List<NetworkRecord> capturedRecords = new();

            // Если запрошен экспорт ИЛИ статистика, нужно включить захват пакетов в память
            /*
            if (!string.IsNullOrWhiteSpace(options.OutPath) || options.PrintStatsToConsole || !string.IsNullOrWhiteSpace(options.StatsPath))
            {
                capturedRecords = new();
            }
            */

            // 6. Запуск основного цикла мониторинга
            RunMonitoring(options.TargetProcesses, capturedRecords, out IReadOnlyDictionary<string, string> dnsCache);

            AppLogger.Info("\n[Мониторинг] Сбор данных завершен.");

            // Если есть кэша DNS, то применяем отложенный резолвинг ко всем записям
            var resolvedRecords = capturedRecords.Select(r => {
                return dnsCache.TryGetValue(r.DestIp, out string? cachedDomain)
                ? r with { Domain = cachedDomain }
                : r;
            }).ToList();

            if (resolvedRecords.Count > 0)
            {
                AppLogger.ResolvedCapture("\n=== ДАННЫЕ ПОСЛЕ ВЫПОЛНЕНИЯ ОТЛОЖЕННОГО РЕЗОЛВИНГА ===\n");
                DataExporter.Output(resolvedRecords, str => AppLogger.ResolvedCapture(str));
            }

            // 7. Экспорт и статистика

            // Экспорт захваченных пакетов
            if (!string.IsNullOrWhiteSpace(options.OutPath)) 
            { 
                DataExporter.Export(resolvedRecords, options.OutPath, options.OutType); 
            }

            // Обработка статистики
            if (options.PrintStatsToConsole || !string.IsNullOrEmpty(options.StatsPath))
            {
                OutputStatistics(resolvedRecords, options.PrintStatsToConsole, options.StatsPath);
            }

            ConsoleHelper.WaitForKeysBeforeExit();

            // 8. Завершение работы утилиты

            // Возвращаем консоле стандартный Z-порядок, если мы его меняли
            if (options.RequestTopMost)
            {
                ConsoleHelper.RestoreWindowOrder();
            }

            return ExitCode.Success;
        }

        /// <summary>
        /// Генерирует аналитический отчет на основе перехваченных записей
        /// и выполняет его вывод в консоль и/или сохранение в текстовый файл.
        /// </summary>
        /// <param name="capturedRecords">Коллекция записей сетевой активности для анализа. Если пуста, вывод отменяется.</param>
        /// <param name="printStatsToConsole">Выводить сформированную статистику в консоль.</param>
        /// <param name="statsPath">Путь для сохранения отчета по статистике.</param>
        private static void OutputStatistics(IReadOnlyList<NetworkRecord>? capturedRecords, bool printStatsToConsole, string? statsPath)
        {
            var report = StatisticsGenerator.GenerateReport(capturedRecords);

            if (report == null)
            {
                AppLogger.Info("\n[Статистика] Нет данных для анализа.");
                return;
            }

            if (printStatsToConsole)
            {
                AppLogger.Statistics(report);
            }

            if (!string.IsNullOrWhiteSpace(statsPath))
            {
                try
                {

                    // Создаем директорию, если она указана, но еще не существует
                    var dir = Path.GetDirectoryName(statsPath);
                    if (!string.IsNullOrWhiteSpace(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    AppLogger.Info($"\n[Статистика] Сохранение в файл: {statsPath}");
                    File.WriteAllText(statsPath, report, System.Text.Encoding.UTF8);
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"\n[Ошибка] Не удалось сохранить статистику: {ex.Message}");
                }

                AppLogger.Info("[Статистика] Успешно завершено.");
            }
        }

        /// <summary>
        /// Обрабатывает логику повышения привилегий (UAC) в зависимости от контекста запуска.
        /// </summary>
        /// <param name="args">Аргументы запуска утилиты.</param>
        /// <param name="forceElevate">Указывает, требуется ли принудительно запустить процесс с повышенными привилегиями.</param>
        /// <returns>Код завершения операции обработки повышения привилегий.</returns>
        private static int HandleElevation(string[] args, bool forceElevate)
        {
            if (ConsoleHelper.IsLaunchedFromShell() && !forceElevate)
            {
                AppLogger.Error("[Ошибка] Для работы NetTracker требуются права администратора.");
                AppLogger.Warning("Запустите оболочку от имени администратора или используйте флаг --elevate (-e) для запуска в новом окне.");
                return ExitCode.AccessDenied;
            }

            try
            {
                var exePath = Process.GetCurrentProcess().MainModule?.FileName;
                var filteredArgs = args.Where(arg => arg != "--elevate" && arg != "-e").ToArray();
                var argsString = string.Join(" ", filteredArgs.Select(a => $"\"{a}\""));
                var shellName = ConsoleHelper.GetParentShellName();

                ProcessStartInfo startInfo = new ProcessStartInfo
                {
                    UseShellExecute = true,
                    Verb = "runas"
                };

                if (shellName != null)
                {
                    startInfo.FileName = shellName;
                    if (ConsoleHelper.IsPowerShell(shellName))
                        startInfo.Arguments = $"-NoExit -Command \"& '{exePath}' {argsString}\"";
                    else
                        startInfo.Arguments = $"/K \"\"{exePath}\" {argsString}\"";
                }
                else
                {
                    startInfo.FileName = exePath!;
                    startInfo.Arguments = argsString;
                }

                Process.Start(startInfo);
                return ExitCode.ElevatedRelaunch;
            }
            catch
            {
                AppLogger.Error("[Ошибка] Для работы утилиты необходимы права администратора.");
                ConsoleHelper.WaitForKeysBeforeExit();
                return ExitCode.AccessDenied;
            }
        }

        /// <summary>
        /// Проверяет наличие целевых процессов. Если список пуст, запрашивает интерактивный ввод у пользователя.
        /// </summary>
        /// <returns>Коллекция имен процессов (без .exe) для фильтрации трафика.</returns>
        private static HashSet<string> GetTargetProcesses()
        {
            var parsedProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Console.Write("Введите имена процессов (через пробел или запятую): ");
            string? input = Console.ReadLine()?.Trim();

            if (string.IsNullOrWhiteSpace(input))
            {
                AppLogger.Warning("Имя процесса не может быть пустым.");
                return parsedProcesses; // Возвращаем пустой
            }

            foreach (var p in input.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries))
            {
                string cleanName = Path.GetFileNameWithoutExtension(p);
                
                if (parsedProcesses.Contains(cleanName))
                {
                    continue;
                }
                else if (!string.IsNullOrWhiteSpace(cleanName))
                {
                    parsedProcesses.Add(cleanName);
                }
            }

            return parsedProcesses;
        }

        /// <summary>
        /// Выполняет настройку интерфейса и запускает объект монитора.
        /// </summary>
        /// <param name="targetProcesses">Набор имён отслеживаемых процессов.</param>
        /// <param name="capturedRecords">
        /// Коллекция для накопления записей перехваченной сетевой активности.
        /// Если <see langword="null"/>, накопление записей не выполняется.
        /// </param>
        private static void RunMonitoring(HashSet<string> targetProcesses, IList<NetworkRecord>? capturedRecords, out IReadOnlyDictionary<string, string> dnsCache)
        {
            AppLogger.Info($"\n[Мониторинг] Ожидание сетевой активности от: {string.Join(", ", targetProcesses)}...");
            AppLogger.Info("[Мониторинг] Нажмите Ctrl+C для завершения...\n");

            AppLogger.Capture(OutputFormatter.GetHeader());
            AppLogger.Capture(OutputFormatter.GetSeparator());

            using (var monitor = new NetworkMonitor(targetProcesses, capturedRecords))
            {
                Console.CancelKeyPress += (sender, e) =>
                {
                    e.Cancel = true;
                    monitor.Stop();
                };

                monitor.Start();

                dnsCache = monitor.DnsCache;
            }
        }
    }
}
