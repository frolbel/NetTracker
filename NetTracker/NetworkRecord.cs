namespace NetTracker
{
    /// <summary>
    /// Неизменяемая запись о перехваченном сетевом соединении.
    /// </summary>
    /// <param name="TimeStamp">Точное время фиксации сетевого события.</param>
    /// <param name="DestIp">Удаленный IP-адрес, к которому обратился процесс.</param>
    /// <param name="DestPort">Удаленный порт подключения.</param>
    /// <param name="Protocol">Сетевой протокол (например, TCP или UDP).</param>
    /// <param name="Domain">DNS-имя (домен), соответствующее IP-адресу, либо пометка о неизвестном домене.</param>
    public readonly record struct NetworkRecord(
        DateTime TimeStamp, 
        string DestIp, 
        int DestPort, 
        string Protocol,
        string Domain)
    {
        /// <summary>
        /// Константа для протокола TCP.
        /// </summary>
        public const string ProtocolTcp = "TCP";

        /// <summary>
        /// Константа для протокола UDP.
        /// </summary>
        public const string ProtocolUdp = "UDP";

        /// <summary>
        /// Константа для неизвестного протокола (используется для обратной совместимости при импорте старых логов).
        /// </summary>
        public const string ProtocolUnknown = "UNK";
    }
}