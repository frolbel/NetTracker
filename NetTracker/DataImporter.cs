using System.Text.Json;

namespace NetTracker
{
    /// <summary>
    /// Отвечает за загрузку ранее сохраненных данных (CSV/JSON) для оффлайн-анализа.
    /// </summary>
    public static class DataImporter
    {
        /// <summary>
        /// Загружает сетевые записи из указанного файла (.json или .csv).
        /// </summary>
        public static IReadOnlyList<NetworkRecord> Import(string filePath)
        {
            if (!File.Exists(filePath))
                throw new FileNotFoundException($"Файл не найден: {filePath}");

            var ext = Path.GetExtension(filePath).ToLowerInvariant();

            return ext switch
            {
                ".json" => ImportJson(filePath),
                ".csv" => ImportCsv(filePath),
                _ => throw new NotSupportedException($"Формат {ext} не поддерживается для импорта. Используйте .json или .csv")
            };
        }

        /// <summary>
        /// Импортирует список сетевых записей из файла формата JSON.
        /// </summary>
        /// <param name="filePath">Полный или относительный путь к JSON-файлу для чтения.</param>
        private static IReadOnlyList<NetworkRecord> ImportJson(string filePath)
        {
            var jsonString = File.ReadAllText(filePath);
            var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

            // JsonSerializer вернет List, который неявно приводится к IReadOnlyList
            return JsonSerializer.Deserialize<NetworkRecord[]>(jsonString, options) ?? Array.Empty<NetworkRecord>();
        }

        /// <summary>
        /// Импортирует список сетевых записей из файла формата CSV.
        /// </summary>
        /// <param name="filePath">Полный или относительный путь к CSV-файлу для чтения.</param>
        /// <returns>Доступный только для чтения список успешно десериализованных записей <see cref="NetworkRecord"/>.</returns>
        /// <remarks>
        /// Метод поддерживает обратную совместимость: 
        /// - Старый формат (4 колонки, версии до 1.4.0) — протоколу автоматически присваивается <see cref="NetworkRecord.ProtocolUnknown"/>.
        /// - Новый формат (5 колонок) — протокол считывается из файла.
        /// </remarks>
        private static IReadOnlyList<NetworkRecord> ImportCsv(string filePath)
        {
            var records = new List<NetworkRecord>();
            var lines = File.ReadAllLines(filePath);

            // Начинаем с 1, чтобы пропустить строку заголовков (старую или новую)
            for (int i = 1; i < lines.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i])) continue;

                var parts = lines[i].Split(';');

                // Базовая проверка: нужно минимум 4 колонки, дата в parts[0] и порт в parts[2]
                if (parts.Length >= 4 &&
                    DateTime.TryParse(parts[0], out var timeStamp) &&
                    int.TryParse(parts[2], out var port))
                {
                    if (parts.Length == 4)
                    {
                        // Старый формат (версии до 1.4.0)
                        // Колонки: TimeStamp(0); DestIp(1); DestPort(2); Domain(3)
                        // Поскольку протокол неизвестен, используем константу ProtocolUnknown
                        records.Add(new NetworkRecord(timeStamp, parts[1], port, NetworkRecord.ProtocolUnknown, parts[3]));
                    }
                    else
                    {
                        // Новый формат (версии 1.4.0+)
                        // Колонки: TimeStamp(0); DestIp(1); DestPort(2); Protocol(3); Domain(4)
                        records.Add(new NetworkRecord(timeStamp, parts[1], port, parts[3], parts[4]));
                    }
                }
            }

            return records; // List безопасно приводится к IReadOnlyList
        }
    }
}
