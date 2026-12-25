using System.Text.Json.Serialization;

namespace Meru.Contracts;

/// <summary>
/// Matches Erolabs.Sdk.APIConfig returned by GET /conf/v2/config.
/// </summary>
public sealed class ErolabsApiConfigResponse
{
    [JsonPropertyName("config")]
    public List<string> Config { get; set; } = [];

    [JsonPropertyName("login")]
    public List<string> Login { get; set; } = [];
}

/// <summary>
/// Matches Erolabs.Sdk.NetworkResponseModel + generic data payload.
/// </summary>
public sealed class ErolabsNetworkResponse<T>
{
    [JsonPropertyName("status")]
    public int Status { get; set; } = 200;

    [JsonPropertyName("errorCode")]
    public int ErrorCode { get; set; } = 0;

    [JsonPropertyName("message")]
    public string Message { get; set; } = string.Empty;

    [JsonPropertyName("data")]
    public T? Data { get; set; }

    public static ErolabsNetworkResponse<T> Ok(T data) => new()
    {
        Status = 200,
        ErrorCode = 0,
        Message = "OK",
        Data = data
    };

    public static ErolabsNetworkResponse<T> Fail(int status, int errorCode, string message) => new()
    {
        Status = status,
        ErrorCode = errorCode,
        Message = message,
        Data = default
    };
}

/// <summary>
/// Matches Erolabs.Sdk.UserInfoMessageResponse.
/// </summary>
public sealed class ErolabsUserInfoData
{
    [JsonPropertyName("userId")]
    public string UserId { get; set; } = string.Empty;

    [JsonPropertyName("coins")]
    public long Coins { get; set; }

    [JsonPropertyName("guest")]
    public bool Guest { get; set; }
}

/// <summary>
/// Matches Erolabs.Sdk.UserBindingStateResponse.
/// </summary>
public sealed class ErolabsUserBindingStateData
{
    [JsonPropertyName("isBound")]
    public bool IsBound { get; set; }

    [JsonPropertyName("gameAccount")]
    public string GameAccount { get; set; } = string.Empty;
}

/// <summary>
/// Matches Erolabs.Sdk.BindingUserPlatformRequestModel.
/// </summary>
public sealed class ErolabsBindGameRequest
{
    [JsonPropertyName("gameId")]
    public string GameId { get; set; } = string.Empty;

    [JsonPropertyName("gameAccount")]
    public string GameAccount { get; set; } = string.Empty;
}

/// <summary>
/// Matches Erolabs.Sdk.BindingUserPlatformResponse.
/// </summary>
public sealed class ErolabsBindGameData
{
    [JsonPropertyName("userId")]
    public string UserId { get; set; } = string.Empty;

    [JsonPropertyName("gameId")]
    public string GameId { get; set; } = string.Empty;

    [JsonPropertyName("gameAccount")]
    public string GameAccount { get; set; } = string.Empty;
}

/// <summary>
/// Matches Erolabs.Sdk.RenewTokenMessageResponse.
/// </summary>
public sealed class ErolabsRenewTokenData
{
    [JsonPropertyName("accessToken")]
    public string AccessToken { get; set; } = string.Empty;

    [JsonPropertyName("refreshToken")]
    public string RefreshToken { get; set; } = string.Empty;
}

/// <summary>
/// Matches Erolabs.Sdk.GamePurchaseStateResponse.
/// </summary>
public sealed class ErolabsGamePurchaseStateData
{
    [JsonPropertyName("purchased")]
    public bool Purchased { get; set; } = true;
}

/// <summary>
/// Request DTO for our custom WebView2 Login/Register portal.
/// </summary>
public sealed class PortalCredentialsRequest
{
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string? DeviceId { get; set; }
}

/// <summary>
/// Response DTO returned to our WebView2 portal JS to notify the Unity SDK.
/// </summary>
public sealed class PortalAuthResponse
{
    public bool Success { get; set; }
    public string? Error { get; set; }
    public string AccessToken { get; set; } = string.Empty;
    public string RefreshToken { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string GameAccountId { get; set; } = string.Empty;
    public string UserCode { get; set; } = string.Empty;
    public string DeviceId { get; set; } = string.Empty;
    public bool IsGuest { get; set; } = false;
    public long Coins { get; set; }
}
