namespace Tunor.Services;

/// <summary>Warnings for a TUN route that would otherwise make a blocked direct network look like a dead tunnel.</summary>
public static class RouteSafety
{
    public const string DirectDefaultWarning =
        "Для трафика без совпавшего правила выбран прямой маршрут. " +
        "При включённом TUN такой трафик пойдёт напрямую через текущую сеть, минуя WARP/VPN. " +
        "Если провайдер блокирует прямой доступ, сеть будет выглядеть недоступной. " +
        "Выбери маршрут через WARP/VPN или добавь правила. Продолжить?";

    public static string? Warning(AppSettings settings) =>
        settings.Tun && ConfigGenerator.FinalSlot(settings.Final).Length == 0
            ? DirectDefaultWarning
            : null;
}
