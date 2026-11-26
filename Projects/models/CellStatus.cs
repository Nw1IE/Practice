using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Projects.models
{
    /// <summary>
    /// Перечисление всех возможных состояний (этапов) аккумуляторной ячейки.
    /// </summary>
    public enum CellStatus
    {
        Pending,               // Ожидает постановки в очередь
        Diagnostics,           // Идёт этап диагностики (CPU-нагрузка)
        WaitingForCharger,     // Ожидает свободный слот зарядного устройства (SemaphoreSlim)
        Charging,              // Идёт зарядка
        WaitingForCalibration, // Ожидает свободный калибровочный стенд (Mutex)
        Calibration,           // Идёт калибровка
        Completed,             // Все этапы успешно завершены
        Canceled,              // Обработка прервана отменой (Ctrl+C или таймаут)
        Faulted                // Произошла необработанная ошибка
    }
}
