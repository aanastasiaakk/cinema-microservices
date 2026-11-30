/* =====================================================================
   Міграція 001 (Лаб. 08): таблиця оброблених інтеграційних подій.
   Ідемпотентність споживачів: EventId — первинний ключ (унікальний), запис
   додається В ТІЙ САМІЙ транзакції, що й зміни копії даних. Повторна доставка
   тієї самої події (той самий EventId) нічого не змінює вдруге.
   Скрипт ідемпотентний — застосовується при кожному старті сервісу.
   ===================================================================== */
IF OBJECT_ID(N'dbo.ProcessedEvents', N'U') IS NULL
CREATE TABLE dbo.ProcessedEvents (
    EventId     UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_ProcessedEvents PRIMARY KEY,
    EventType   NVARCHAR(200)    NOT NULL,
    Queue       NVARCHAR(200)    NOT NULL,
    OccurredAt  DATETIME2(3)     NOT NULL,   -- час події у сервісі-власнику
    ProcessedAt DATETIME2(3)     NOT NULL CONSTRAINT DF_ProcessedEvents_ProcessedAt DEFAULT SYSUTCDATETIME()
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ProcessedEvents_ProcessedAt')
    CREATE INDEX IX_ProcessedEvents_ProcessedAt ON dbo.ProcessedEvents (ProcessedAt);   -- очищення старих записів
GO
