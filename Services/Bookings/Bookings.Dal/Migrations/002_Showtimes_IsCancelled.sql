/* =====================================================================
   Міграція 002 (Лаб. 08): копія сеансу знає, що сеанс скасовано в Каталозі
   (подія ShowtimeChanged з Change = "cancelled"). На скасований сеанс нові
   бронювання не приймаються; уже оформлені квитки — знімок, їх не змінюємо.
   ===================================================================== */
IF COL_LENGTH(N'dbo.Showtimes', N'IsCancelled') IS NULL
    ALTER TABLE dbo.Showtimes ADD IsCancelled BIT NOT NULL CONSTRAINT DF_Showtimes_IsCancelled DEFAULT 0;
GO
