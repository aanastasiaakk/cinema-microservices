namespace Bookings.Domain.Models;

/// <summary>
/// Локальна копія сеансу з Каталогу (dbo.Showtimes у CinemaBooking).
/// Id = Id у CinemaCatalog, MovieId — посилання без FK. Поля оновлюються подіями з Каталогу (Лаб. 08).
/// </summary>
public class Showtime
{
    public long Id { get; set; }
    public long MovieId { get; set; }
    public string MovieTitle { get; set; } = "";
    public string HallName { get; set; } = "";
    public DateTime StartsAt { get; set; }
    public decimal BasePrice { get; set; }
    public int Capacity { get; set; }
    /// <summary>Час останньої ЗАСТОСОВАНОЇ зміни з Каталогу (OccurredAt події) — захист від подій не по порядку.</summary>
    public DateTime SyncedAt { get; set; }
    /// <summary>Сеанс скасовано в Каталозі (Лаб. 08, міграція 002).</summary>
    public bool IsCancelled { get; set; }
}
