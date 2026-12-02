using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace NetTracker
{
    /// <summary>
    /// Предоставляет вспомогательные методы для работы с консольным окном Windows.
    /// </summary>
    /// <remarks>
    /// Включает вызовы Win32 API для определения родительской оболочки, проверки прав администратора,
    /// изменения Z-порядка окна (поверх других окон) и умного управления закрытием сессии.
    /// </remarks>
    public static class ConsoleHelper
    {
        // Константы для имен оболочек
        private const string ShellCmd = "cmd";        
        private const string ShellPowerShell = "powershell";        
        private const string ShellPwsh = "pwsh";
        
        // Расширения
        private const string ExeExtension = ".exe";

        /// <summary>    
        /// Возвращает список идентификаторов процессов (PID), прикрепленных к текущему окну консоли.
        /// Используется для определения того, запущена ли утилита самостоятельно (например, двойным кликом по ярлыку)  
        /// или внутри существующей оболочки (cmd.exe, powershell.exe).
        /// </summary>    
        /// <param name="processList">Массив для получения списка PID.</param>    
        /// <param name="processCount">Размер переданного массива.</param>    
        /// <returns>Количество процессов, прикрепленных к консоли, или 0 в случае ошибки.</returns>
        /// <remarks>
        /// Если передать массив <paramref name="processList"/> из 1 элемента, функция вернет общее количество процессов в консоли.
        /// </remarks>
        [DllImport("kernel32.dll")]
        private static extern uint GetConsoleProcessList(uint[] processList, uint processCount);

        /// <summary>
        /// Возвращает дескриптор (HWND) окна, связанного с вызывающим процессом консоли.
        /// </summary>
        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern IntPtr GetConsoleWindow();

        /// <summary>
        /// Изменяет размер, позицию и Z-порядок дочернего, всплывающего или окна верхнего уровня.
        /// </summary>
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        /// <summary>
        /// Константа для указания Z-порядка окна. Помещает окно поверх всех остальных не-TopMost окон (даже когда оно неактивно).
        /// </summary>
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        /// <summary>    
        /// Константа для указания Z-порядка окна. Помещает окно позади всех TopMost окон (обычное поведение).
        /// </summary>    
        private static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);

        /// <summary>
        /// Флаг SetWindowPos: Сохраняет текущий размер окна (игнорирует параметры cx и cy).
        /// </summary>
        private const uint SWP_NOSIZE = 0x0001;

        /// <summary>
        /// Флаг SetWindowPos: Сохраняет текущую позицию окна (игнорирует параметры X и Y).
        /// </summary>
        private const uint SWP_NOMOVE = 0x0002;

        /// <summary>
        /// Содержит базовую информацию о процессе, включая идентификатор родительского процесса.
        /// Используется при вызове низкоуровневой функции NtQueryInformationProcess.
        /// </summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_BASIC_INFORMATION
        {
            public IntPtr ExitStatus;
            public IntPtr PebBaseAddress;
            public IntPtr AffinityMask;
            public IntPtr BasePriority;
            public IntPtr UniqueProcessId;
            
            /// <summary>
            /// Идентификатор родительского процесса (InheritedFromUniqueProcessId).
            /// </summary>
            public IntPtr InheritedFromUniqueProcessId;
        }

        /// <summary>
        /// Извлекает информацию о заданном процессе из системных структур Windows.
        /// </summary>
        /// <param name="processHandle">Дескриптор процесса.</param>
        /// <param name="processInformationClass">Тип извлекаемой информации (0 для базовой информации).</param>
        /// <param name="processInformation">Ссылка на структуру для получения данных.</param>
        /// <param name="processInformationLength">Размер структуры в байтах.</param>
        /// <param name="returnLength">Количество фактически записанных байт.</param>
        /// <returns>Статус NTSTATUS (0 в случае успеха).</returns>
        [DllImport("ntdll.dll")]
        private static extern int NtQueryInformationProcess(
            IntPtr processHandle,
            int processInformationClass,
            ref PROCESS_BASIC_INFORMATION processInformation,
            int processInformationLength,
            out int returnLength);

        /// <summary>        
        /// Определяет, запущена ли программа из существующей оболочки (CMD, PowerShell)
        /// или в собственном выделенном окне.
        /// </summary>
        /// <returns>True, если программа запущена в существующей консоли; False, если в собственном окне.</returns>
        public static bool IsLaunchedFromShell()
        {
            uint[] processList = new uint[1];
            uint count = GetConsoleProcessList(processList, 1);
            return count > 1;
        }

        /// <summary>
        /// Ожидает нажатия клавиши перед выходом, только если программа 
        /// запущена в собственном окне (например, через двойной клик в проводнике).
        /// </summary>
        public static void WaitForKeysBeforeExit()
        {
            // Если в списке процессов консоли только один процесс (наш),
            // значит окно закроется сразу после завершения программы.
            if (!IsLaunchedFromShell())
            {
                Console.WriteLine("\nНажмите любую клавишу, чтобы выйти...");
                Console.ReadKey(true);
            }
        }

        /// <summary>
        /// Определяет имя исполняемого файла родительской оболочки (cmd, powershell, pwsh), 
        /// из которой был запущен текущий экземпляр NetTracker.
        /// </summary>
        /// <returns>
        /// Имя файла оболочки с расширением (например, "powershell.exe"),
        /// либо null, если программа запущена не из известной консоли.
        /// </returns>
        public static string? GetParentShellName()
        {
            if (!IsLaunchedFromShell())
            {
                //  Программа запущена не из родительской оболочки
                return null;
            }

            try
            {
                PROCESS_BASIC_INFORMATION pbi = new PROCESS_BASIC_INFORMATION();
                int returnLength;
                IntPtr handle = Process.GetCurrentProcess().Handle;

                // Вызываем системную функцию для получения ID родителя
                if (NtQueryInformationProcess(handle, 0, ref pbi, Marshal.SizeOf(pbi), out returnLength) == 0)
                {
                    using (var parentProcess = Process.GetProcessById(pbi.InheritedFromUniqueProcessId.ToInt32()))
                    {
                        string name = parentProcess.ProcessName.ToLower();
                        // Проверяем, является ли родитель известной консольной оболочкой
                        if (name == ShellCmd || name == ShellPowerShell || name == ShellPwsh)
                        {
                            return $"{name}{ExeExtension}";
                        }
                    }
                }
            }
            catch
            {
                // В случае ошибки доступа или отсутствия процесса игнорируем и возвращаем дефолт
            }

            // Запущена не из родительской оболочки
            return null;
        }

        /// <summary>
        /// Проверяет, является ли имя оболочки производной от PowerShell (powershell.exe или pwsh.exe).
        /// </summary>
        public static bool IsPowerShell(string shellName)
        {            
            if (string.IsNullOrEmpty(shellName))
            { 
                return false;
            }

            var name = shellName.ToLower().Replace(ExeExtension, "");
            
            return name == ShellPowerShell || name == ShellPwsh;   
        }

        /// <summary>
        /// Делает текущее окно консоли отображаемым поверх всех остальных окон.
        /// Работает только если программа была запущена в собственном окне (не внутри существующей сессии CMD/PowerShell).
        /// </summary>
        public static void MakeTopMost()
        {
            IntPtr hWnd = GetConsoleWindow();
            if (hWnd != IntPtr.Zero)
            {
                // Меняем Z-порядок окна, не изменяя его позицию и размер
                SetWindowPos(hWnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE);
            }
        }

        /// <summary>
        /// Снимает атрибут "поверх всех окон" с текущего окна консоли, возвращая его в стандартный режим.
        /// </summary>
        public static void RestoreWindowOrder()
        {
            IntPtr hWnd = GetConsoleWindow();
            if (hWnd != IntPtr.Zero)
            {
                // Возвращаем обычный Z-порядок, не изменяя позицию и размер
                SetWindowPos(hWnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE);
            }
        }

        /// <summary>
        /// Разрешает путь ярлыка Windows (.lnk) в путь к целевому объекту.
        /// </summary>
        /// <param name="path">Путь к файлу (возможно, ярлыку).</param>
        /// <returns>Путь к целевому файлу, если это ярлык; иначе — исходный путь.</returns>
        /// <remarks>
        /// Используется для поддержки "интерактивного запуска" путем перетаскивания ярлыка 
        /// приложения с рабочего стола на исполняемый файл NetTracker.
        /// </remarks>
        public static string ResolveShortcut(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                return path;
            }

            try
            {
                // Используем COM-объект WScript.Shell через динамическое связывание
                Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return path;

                dynamic shell = Activator.CreateInstance(shellType)!;
                var shortcut = shell.CreateShortcut(path);
                string targetPath = shortcut.TargetPath;

                return string.IsNullOrWhiteSpace(targetPath) ? path : targetPath;
            }
            catch
            {
                // В случае ошибки (например, поврежденный ярлык) возвращаем исходный путь
                return path;
            }
        }
    }
}
