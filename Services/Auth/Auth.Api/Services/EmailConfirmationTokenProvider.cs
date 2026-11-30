using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Auth.Api.Services;

/// <summary>Окремий провайдер для токенів підтвердження email: 24 години (токени скидання пароля — 2 години).</summary>
public sealed class EmailConfirmationTokenProvider<TUser>(IDataProtectionProvider dataProtectionProvider,
    IOptions<EmailConfirmationTokenProviderOptions> options, ILogger<DataProtectorTokenProvider<TUser>> logger)
    : DataProtectorTokenProvider<TUser>(dataProtectionProvider, options, logger) where TUser : class
{
    public const string Name = "EmailConfirmation";
}

public sealed class EmailConfirmationTokenProviderOptions : DataProtectionTokenProviderOptions
{
    public EmailConfirmationTokenProviderOptions()
    {
        Name = EmailConfirmationTokenProvider<object>.Name;
        TokenLifespan = TimeSpan.FromHours(24);
    }
}
