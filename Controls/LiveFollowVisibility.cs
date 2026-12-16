using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;

namespace ChatAvi;

public sealed partial class LiveFollowVisibility : IValueConverter
{
    internal HashSet<string> Logins { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> Lobby { get; } = new(StringComparer.Ordinal);

    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is string login && (Logins.Contains(login) || Lobby.Contains(login)) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}
