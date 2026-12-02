using System.Text;
using System.Text.Json;

namespace NetTracker
{
    /// <summary>
    /// Описание сохранения перехваченных данных в файл после завершения мониторинга.
    /// </summary>
    public static class DataExporter
    {
        public static void Export(IReadOnlyList<NetworkRecord>? records, string filePath, ExportFormat format)
        {
            if (records == null || records.Count == 0)
            {
                AppLogger.Info("\n[Экспорт] Нет данных для сохранения.");
                return;
            }

            try
            {
                AppLogger.Info($"\n[Экспорт] Сохранение в файл: {filePath} (Формат: {format})...");

                // Создаем директорию, если она указана, но еще не существует
                var dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                switch (format)
                {
                    case ExportFormat.Csv:
                        ExportCsv(records, filePath);
                        break;
                    case ExportFormat.Json:
                        ExportJson(records, filePath);
                        break;
                    case ExportFormat.Host:
                        ExportHost(records, filePath, useDummyIp: false);
                        break;
                    case ExportFormat.Dummy:
                        ExportHost(records, filePath, useDummyIp: true);
                        break;
                    case ExportFormat.Raw:
                    default:
                        ExportRaw(records, filePath);
                        break;
                }

                AppLogger.Info("[Экспорт] Успешно завершено.");
            }
            catch (Exception ex)
            {
                AppLogger.Error($"\n[Ошибка экспорта] Не удалось сохранить файл: {ex.Message}");
            }
        }

        /// <summary>
        /// Форматирует и выводит коллекцию сетевых записей в виде текстовой таблицы, используя предоставленный делегат записи.
        /// </summary>
        /// <param name="records">Коллекция подготовленных сетевых записей для вывода.</param>
        /// <param name="writer">Делегат, определяющий куда будет записана каждая строка (например, в файл или в логгер консоли).</param>
        /// <remarks>
        /// Метод централизует логику отрисовки заголовков, разделителей и строк данных. 
        /// Позволяет переиспользовать один и тот же формат вывода как для консоли (через <c>AppLogger</c>), 
        /// так и для экспорта в текстовые форматы (например, RAW-файлы).
        /// </remarks>
        public static void Output(IReadOnlyList<NetworkRecord> records, Action<string> writer)
        {
            writer(OutputFormatter.GetHeader());
            writer(OutputFormatter.GetSeparator());
            foreach (var r in records)
            {
                writer(OutputFormatter.FormatRecord(r));
            }
            writer(OutputFormatter.GetSeparator());
        }

        /// <summary>
        /// Экспортирует коллекцию сетевых записей в файл формата Raw.
        /// </summary>
        /// <param name="records">Коллекция перехваченных сетевых событий для экспорта.</param>
        /// <param name="filePath">Полный или относительный путь к целевому файлу Raw.</param>
        private static void ExportRaw(IReadOnlyList<NetworkRecord> records, string filePath)
        {
            using var writer = new StreamWriter(filePath, false, Encoding.UTF8);
            Output(records, writer.WriteLine);
        }

        /// <summary>
        /// Экспортирует коллекцию сетевых записей в файл формата Csv.
        /// </summary>
        /// <param name="records">Коллекция перехваченных сетевых событий для экспорта.</param>
        /// <param name="filePath">Полный или относительный путь к целевому файлу Csv.</param>
        private static void ExportCsv(IReadOnlyList<NetworkRecord> records, string filePath)
        {
            using var writer = new StreamWriter(filePath, false, Encoding.UTF8);
            writer.WriteLine("TimeStamp;DestIp;DestPort;Protocol;Domain");
            foreach (var r in records)
            {
                writer.WriteLine($"{r.TimeStamp:O};{r.DestIp};{r.DestPort};{r.Protocol};{r.Domain}");
            }
        }

        /// <summary>
        /// Экспортирует коллекцию сетевых записей в файл формата JSON.
        /// </summary>
        /// <param name="records">Коллекция перехваченных сетевых событий для экспорта.</param>
        /// <param name="filePath">Полный или относительный путь к целевому файлу JSON.</param>
        /// <remarks>
        /// При сериализации используется <see cref="System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping"/> 
        /// для предотвращения избыточного экранирования кириллицы и специальных символов.
        /// </remarks>
        private static void ExportJson(IReadOnlyList<NetworkRecord> records, string filePath)
        {
            var options = new JsonSerializerOptions 
            { 
                WriteIndented = true,
                // Разрешаем сериализатору не экранировать кириллицу и другие символы
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };
            var jsonString = JsonSerializer.Serialize(records, options);
            File.WriteAllText(filePath, jsonString, Encoding.UTF8);
        }

        /// <summary>
        /// Экспортирует коллекцию сетевых записей в файл формата Host или Dummy.
        /// Формат экспорта зависит от <paramref name="useDummyIp"/>.
        /// </summary>
        /// <param name="records">Коллекция перехваченных сетевых событий для экспорта.</param>
        /// <param name="filePath">Полный или относительный путь к целевому файлу.</param>
        /// <param name="useDummyIp">Экспортирует коллекцию сетевых записей в формате Dummy.</param>
        private static void ExportHost(IReadOnlyList<NetworkRecord> records, string filePath, bool useDummyIp)
        {
            // Исключаем неизвестные домены и убираем дубликаты пар (IP + Домен)
            var uniqueEntries = records
                .Where(r => r.Domain != NetworkMonitor.UnknownDomainText)
                .Select(r => new { r.DestIp, r.Domain })
                .Distinct();

            using var writer = new StreamWriter(filePath, false, Encoding.UTF8);
            writer.WriteLine("# Сгенерировано NetTracker");
            foreach (var entry in uniqueEntries)
            {
                var ip = useDummyIp ? "127.0.0.1" : entry.DestIp;
                writer.WriteLine($"{ip}\t{entry.Domain}");
            }
        }
    }
}
