using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Projects.models
{
    /// <summary>
    /// Модель одной аккумуляторной ячейки, проходящей цикл испытаний на станции.
    /// </summary>
    public class Cell
    {
        // init означает, что свойство задается только при создании объекта и дальше не меняется
        public int Id { get; init; }                    // Уникальный номер ячейки (от 1 до 20)
        public int DiagnosticIterations { get; init; }  // Сколько математических итераций делать на этапе диагностики
        public int ChargeDurationMs { get; init; }      // Длительность зарядки ячейки (в миллисекундах)
        public int CalibrationDurationMs { get; init; } // Длительность калибровки ячейки (в миллисекундах)

        // Изменяемые поля состояния ячейки в ходе обработки
        public CellStatus Status { get; set; } = CellStatus.Pending; // Текущий этап жизненного цикла
        public DateTime? StartTime { get; set; }                     // Время начала обработки
        public DateTime? EndTime { get; set; }                       // Время завершения обработки
        public string? ErrorMessage { get; set; }                    // Текст ошибки, если ячейка завершилась со сбоем
    }
}
