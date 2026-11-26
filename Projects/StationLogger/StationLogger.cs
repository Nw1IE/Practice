using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Projects.StationLogger
{
    /// <summary>
    /// Потокобезопасный логгер станции: выводит сообщения в консоль без перемешивания строк из разных потоков.
    /// </summary>
    public class StationLogger
    {
        // Объект-заглушка для блокировки lock: в один момент времени писать в консоль может только один поток
        private readonly object _lockObj = new();

        /// <summary>
        /// Выводит сообщение, относящееся к конкретной ячейке (с временем, ID потока и ID ячейки).
        /// </summary>
        public void Log(int cellId, string status, string message)
        {
            var timestamp = DateTime.Now.ToString("HH:mm:ss.fff");
            var threadId = Environment.CurrentManagedThreadId; // Номер текущего потока из ThreadPool

            // lock не даёт двум потокам одновременно писать в Console.WriteLine (иначе строки бы склеились)
            lock (_lockObj)
            {
                Console.WriteLine($"[{timestamp}] [Thr-{threadId,2}] [Cell-{cellId,2}] {status,-22} | {message}");
            }
        }

        /// <summary>
        /// Выводит системное сообщение (старт станции, отмена, статистика).
        /// </summary>
        public void LogSystem(string message)
        {
            var timestamp = DateTime.Now.ToString("HH:mm:ss.fff");
            var threadId = Environment.CurrentManagedThreadId;

            lock (_lockObj)
            {
                Console.WriteLine($"[{timestamp}] [Thr-{threadId,2}] [ SYSTEM ] {message}");
            }
        }
    }
}
