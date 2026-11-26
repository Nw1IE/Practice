using System;
using System.Collections.Concurrent; 
using System.Threading;              
using Projects.models;
using Projects.StationLogger;

namespace Projects;

class Program
{
    // --- Константы конфигурации станции испытаний ---
    private const int TotalCells = 20;            // Всего аккумуляторных ячеек в партии
    private const int ChargerSlots = 4;           // Одновременно могут заряжаться максимум 4 ячейки (ёмкость семафора)
    private const int DiagnosticIter = 100000;    // Количество вычислений на этапе диагностики
    private const int MinChargeMs = 300;          // Минимальное время зарядки (мс)
    private const int MaxChargeMs = 900;          // Максимальное время зарядки (мс)
    private const int MinCalibrationMs = 100;     // Минимальное время калибровки (мс)
    private const int MaxCalibrationMs = 300;     // Максимальное время калибровки (мс)
    private const int AutoCancelTimeoutMs = 0;    // Если > 0, включит автоотмену через указанное число миллисекунд

    static async Task Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var logger = new global::Projects.StationLogger.StationLogger();

        logger.LogSystem("=== Инициализация станции испытания аккумуляторных ячеек ===");

        // Смотрим, сколько свободных потоков есть в пуле потоков (ThreadPool) до старта работы
        ThreadPool.GetAvailableThreads(out int workerThreadsStart, out int completionPortThreadsStart);
        logger.LogSystem($"Доступно потоков в пуле на старте: WorkerThreads = {workerThreadsStart}, CompletionPort = {completionPortThreadsStart}");

        // --- Примитивы синхронизации (основная суть задания) ---
        // 1. SemaphoreSlim(4, 4) — пропускает одновременно не более 4 потоков (4 слота зарядки).
        using var semaphore = new SemaphoreSlim(ChargerSlots, ChargerSlots);
        // 2. Mutex — строгая блокировка «только 1 поток за раз» (1 общий калибровочный стенд).
        using var mutex = new Mutex();
        // 3. CancellationTokenSource — механизм «мягкой» отмены всех задач (по Ctrl+C или таймауту).
        using var cts = new CancellationTokenSource();
        // 4. CountdownEvent(20) — обратный счётчик: главный поток ждёт, пока все 20 ячеек вызовут Signal().
        using var countdown = new CountdownEvent(TotalCells);

        // Потокобезопасный словарь для сохранения результатов каждой ячейки из разных потоков
        var results = new ConcurrentDictionary<int, ProcessingResult>();

        // Счётчики итогов (будут меняться из разных потоков через Interlocked.Increment)
        int completedCount = 0;
        int canceledCount = 0;
        int faultedCount = 0;

        // Перехватываем нажатие Ctrl+C в консоли, чтобы вместо мгновенного обрыва аккуратно отменить все задачи
        Console.CancelKeyPress += (sender, eventArgs) =>
        {
            eventArgs.Cancel = true; // Не даём процессу упасть сразу, хотим корректно завершить потоки
            logger.LogSystem("Получен сигнал аварийной остановки (Ctrl+C)... Запрос отмены.");
            cts.Cancel(); // Сигнализируем токену отмены, что пора сворачиваться
        };

        // Если задан таймаут автоотмены > 0, токен отменится автоматически через AutoCancelTimeoutMs
        if (AutoCancelTimeoutMs > 0)
        {
            cts.CancelAfter(AutoCancelTimeoutMs);
            logger.LogSystem($"Включена автоматическая отмена через {AutoCancelTimeoutMs} мс.");
        }

        // Создаём массив из 20 ячеек со случайным временем зарядки и калибровки
        var random = new Random();
        var cells = new Cell[TotalCells];
        for (int i = 0; i < TotalCells; i++)
        {
            cells[i] = new Cell
            {
                Id = i + 1,
                DiagnosticIterations = DiagnosticIter,
                ChargeDurationMs = random.Next(MinChargeMs, MaxChargeMs + 1),
                CalibrationDurationMs = random.Next(MinCalibrationMs, MaxCalibrationMs + 1)
            };
        }

        logger.LogSystem($"Партия из {TotalCells} ячеек успешно создана в памяти. Запуск обработки в ThreadPool...");
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        // Ставим обработку каждой из 20 ячеек в очередь пула потоков (ThreadPool)
        foreach (var cell in cells)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    // Основной технологический цикл для одной ячейки
                    ProcessCell(cell, semaphore, mutex, cts.Token, logger);
                }
                catch (Exception ex)
                {
                    // На случай непредвиденной ошибки внутри ProcessCell
                    cell.Status = CellStatus.Faulted;
                    cell.ErrorMessage = ex.Message;
                    logger.Log(cell.Id, cell.Status.ToString(), $"Критическая ошибка: {ex.Message}");
                }
                finally
                {
                    // Блок finally выполняется ВСЕГДА (успех, отмена или ошибка)
                    cell.EndTime = DateTime.Now;
                    results[cell.Id] = new ProcessingResult
                    {
                        CellId = cell.Id,
                        FinalStatus = cell.Status,
                        StartTime = cell.StartTime,
                        EndTime = cell.EndTime,
                        ErrorMessage = cell.ErrorMessage
                    };

                    // Interlocked.Increment атомарно увеличивает счётчик (безопасно при одновременном доступе из нескольких потоков)
                    switch (cell.Status)
                    {
                        case CellStatus.Completed:
                            Interlocked.Increment(ref completedCount);
                            break;
                        case CellStatus.Canceled:
                            Interlocked.Increment(ref canceledCount);
                            break;
                        case CellStatus.Faulted:
                            Interlocked.Increment(ref faultedCount);
                            break;
                    }

                    // Уменьшаем счётчик CountdownEvent на 1: эта ячейка полностью закончила работу
                    countdown.Signal();
                }
            });
        }

        // Асинхронно ждём, пока все 20 ячеек отсигналят countdown.Signal()
        bool finishedCleanly = await Task.Run(() =>
        {
            while (!countdown.IsSet)
            {
                // Если нажали Ctrl+C, даём потокам максимум 10 секунд на корректное завершение
                if (cts.IsCancellationRequested)
                {
                    return countdown.Wait(TimeSpan.FromSeconds(10));
                }
                Thread.Sleep(50);
            }
            return true;
        });

        stopwatch.Stop();

        if (!finishedCleanly)
        {
            logger.LogSystem("ВНИМАНИЕ: Превышен лимит ожидания завершения задач после запроса отмены!");
        }

        logger.LogSystem("Обработка партии завершена. Вывод итоговой статистики...");

        ThreadPool.GetAvailableThreads(out int workerThreadsEnd, out int completionPortThreadsEnd);

        // Выводим итоговую сводку по всей партии ячеек
        Console.WriteLine("\n==================================================");
        Console.WriteLine("               ИТОГОВАЯ СТАТИСТИКА                ");
        Console.WriteLine("==================================================");
        Console.WriteLine($" Общее количество ячеек              : {TotalCells}");
        Console.WriteLine($" Успешно завершено (Completed)       : {completedCount}");
        Console.WriteLine($" Отменено (Canceled)                 : {canceledCount}");
        Console.WriteLine($" Завершено с ошибкой (Faulted)       : {faultedCount}");
        Console.WriteLine($" Сумма статусов (проверка ТЗ)        : {completedCount + canceledCount + faultedCount}");
        Console.WriteLine($" Общее время выполнения партии       : {stopwatch.ElapsedMilliseconds} мс");
        Console.WriteLine($" Доступно потоков в пуле (Старт)     : {workerThreadsStart}");
        Console.WriteLine($" Доступно потоков в пуле (Конец)     : {workerThreadsEnd}");
        Console.WriteLine("==================================================\n");
    }

    /// <summary>
    /// Полный цикл обработки одной ячейки: Диагностика -> Зарядка (SemaphoreSlim) -> Калибровка (Mutex).
    /// </summary>
    private static void ProcessCell(Cell cell, SemaphoreSlim semaphore, Mutex mutex, CancellationToken cancellationToken, global::Projects.StationLogger.StationLogger logger)
    {
        cell.StartTime = DateTime.Now;
        logger.Log(cell.Id, "Queued", "Ячейка поставлена в очередь");

        // Если отмена уже запрошена ещё до старта — сразу выходим со статусом Canceled
        if (cancellationToken.IsCancellationRequested)
        {
            cell.Status = CellStatus.Canceled;
            logger.Log(cell.Id, cell.Status.ToString(), "Отменена до начала обработки");
            return;
        }

        try
        {
            // === ЭТАП 1: Диагностика (нагрузка на процессор, выполняется параллельно без ограничений) ===
            cell.Status = CellStatus.Diagnostics;
            logger.Log(cell.Id, cell.Status.ToString(), "Диагностика начата");

            double dummyCalc = 0;
            for (int i = 0; i < cell.DiagnosticIterations; i++)
            {
                dummyCalc += Math.Sqrt(i) * Math.Sin(i);

                // Каждые 10 000 шагов проверяем, не нажал ли пользователь Ctrl+C
                if (i % 10000 == 0 && cancellationToken.IsCancellationRequested)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }
            logger.Log(cell.Id, "DiagnosticsDone", "Диагностика успешно завершена");

            // === ЭТАП 2: Зарядка (ограничено семафором — не более 4 ячеек одновременно) ===
            cell.Status = CellStatus.WaitingForCharger;
            logger.Log(cell.Id, cell.Status.ToString(), "Ожидание доступного слота зарядки");

            bool semaphoreAcquired = false;
            try
            {
                // Блокируем поток, пока не освободится хотя бы 1 из 4 слотов зарядки (или не придёт отмена)
                semaphore.Wait(cancellationToken);
                semaphoreAcquired = true;
            }
            catch (OperationCanceledException)
            {
                cell.Status = CellStatus.Canceled;
                logger.Log(cell.Id, "ChargeWaitCanceled", "Ожидание слота зарядки прервано отменой");
                return;
            }

            try
            {
                cell.Status = CellStatus.Charging;
                logger.Log(cell.Id, cell.Status.ToString(), $"Зарядка начата (длительность: {cell.ChargeDurationMs} мс)");

                // Имитируем зарядку: ждём ChargeDurationMs, но если сработает cancellationToken.WaitHandle — выйдем мгновенно!
                bool canceledDuringCharge = WaitHandle.WaitAny(new[] { cancellationToken.WaitHandle }, cell.ChargeDurationMs) == 0;

                if (canceledDuringCharge || cancellationToken.IsCancellationRequested)
                {
                    cell.Status = CellStatus.Canceled;
                    logger.Log(cell.Id, "ChargingInterrupted", "Зарядка прервана отменой");
                    return;
                }

                logger.Log(cell.Id, "ChargingDone", "Зарядка завершена");
            }
            finally
            {
                // Обязательно освобождаем слот семафора в finally, чтобы другие ячейки не зависли навсегда
                if (semaphoreAcquired)
                {
                    semaphore.Release();
                    logger.Log(cell.Id, "ChargerReleased", "Слот зарядки освобожден");
                }
            }

            // === ЭТАП 3: Калибровка (ограничено мьютексом — строго 1 ячейка за раз) ===
            cell.Status = CellStatus.WaitingForCalibration;
            logger.Log(cell.Id, cell.Status.ToString(), "Ожидание калибровочного стенда");

            bool mutexAcquired = false;
            try
            {
                // Ждём либо освобождения мьютекса (индекс 0), либо сигнала отмены (индекс 1)
                int waitIndex = WaitHandle.WaitAny(new WaitHandle[] { mutex, cancellationToken.WaitHandle });

                if (waitIndex == 1 || cancellationToken.IsCancellationRequested)
                {
                    cell.Status = CellStatus.Canceled;
                    logger.Log(cell.Id, "CalibrationWaitCanceled", "Ожидание калибровочного стенда прервано отменой");

                    // Если мьютекс всё-таки успел захватиться в тот же миг, когда пришла отмена — освобождаем его
                    if (waitIndex == 0)
                    {
                        mutex.ReleaseMutex();
                    }
                    return;
                }

                mutexAcquired = true;

                if (cancellationToken.IsCancellationRequested)
                {
                    cell.Status = CellStatus.Canceled;
                    logger.Log(cell.Id, "CalibrationCanceled", "Отмена зафиксирована после получения стенда");
                    return;
                }

                cell.Status = CellStatus.Calibration;
                logger.Log(cell.Id, cell.Status.ToString(), $"Калибровка начата (длительность: {cell.CalibrationDurationMs} мс)");

                // Имитируем калибровку с возможностью мгновенного прерывания по отмене
                bool canceledDuringCalibration = WaitHandle.WaitAny(new[] { cancellationToken.WaitHandle }, cell.CalibrationDurationMs) == 0;

                if (canceledDuringCalibration || cancellationToken.IsCancellationRequested)
                {
                    cell.Status = CellStatus.Canceled;
                    logger.Log(cell.Id, "CalibrationInterrupted", "Калибровка прервана отменой");
                    return;
                }

                logger.Log(cell.Id, "CalibrationDone", "Калибровка успешно завершена");
            }
            finally
            {
                // Освобождать Mutex должен обязательно тот же поток, который его захватил
                if (mutexAcquired)
                {
                    mutex.ReleaseMutex();
                    logger.Log(cell.Id, "CalibrationReleased", "Калибровочный стенд освобожден");
                }
            }

            // Все три этапа пройдены успешно
            cell.Status = CellStatus.Completed;
            logger.Log(cell.Id, cell.Status.ToString(), "Ячейка успешно прошла весь технологический цикл");
        }
        catch (OperationCanceledException)
        {
            cell.Status = CellStatus.Canceled;
            logger.Log(cell.Id, "Canceled", "Операция отменена");
        }
        catch (Exception ex)
        {
            cell.Status = CellStatus.Faulted;
            cell.ErrorMessage = ex.Message;
            logger.Log(cell.Id, "Faulted", $"Ошибка при обработке ячейки: {ex.Message}");
        }
    }
}
