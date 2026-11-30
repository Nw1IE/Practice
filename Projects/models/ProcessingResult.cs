using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Projects.models
{
    /// <summary>
    /// Итоговый отчет по обработке одной ячейки (сохраняется в ConcurrentDictionary).
    /// </summary>
    public class ProcessingResult
    {
        public int CellId { get; init; }             // Номер ячейки
        public CellStatus FinalStatus { get; init; } // Финальный статус (Completed / Canceled / Faulted)
        public DateTime? StartTime { get; init; }    // Время старта
        public DateTime? EndTime { get; init; }      // Время окончания
        public string? ErrorMessage { get; init; }   // Сообщение об ошибке (если была)
    }
}
