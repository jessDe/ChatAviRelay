using System.Drawing;
using System.ComponentModel;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace ChatAvi;

public sealed partial class ChannelPortraitConverter : IValueConverter
{
    private readonly Dictionary<string, ChannelPortrait> portraits = new(StringComparer.OrdinalIgnoreCase);

    internal ChannelPortrait For(string login)
    {
        if (!portraits.TryGetValue(login, out var portrait))
            portraits[login] = portrait = new ChannelPortrait(login);
        return portrait;
    }

    internal void Load(ChatArtwork artwork, Bitmap atlas)
    {
        foreach (var login in artwork.Channels)
        {
            if (artwork.ChannelIcon(login) is { } symbol && ChatArtwork.SlotAt(symbol, 0) is int slot)
                For(login).Baked = new PickerEmote(artwork.At(slot), atlas).Thumbnail;
        }
    }

    public object? Convert(object value, Type targetType, object parameter, string language) =>
        value is string login ? For(login) : null;

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}

public sealed partial class ChannelPortrait(string login) : INotifyPropertyChanged
{
    public string Login { get; } = login;
    public event PropertyChangedEventHandler? PropertyChanged;
    internal ImageSource? Baked { get; set; }
    internal long NextLookup { get; private set; }
    internal Uri? Url => url;
    private Uri? url;
    private BitmapImage? remote;
    private bool failed;

    // WinUI asks for this property when it realizes a picker row.
    public ImageSource? Picture
    {
        get
        {
            if (url == null || failed) return Baked;
            if (remote != null) return remote;
            remote = new BitmapImage { DecodePixelWidth = 64 };
            remote.ImageFailed += (sender, _) =>
            {
                if (!ReferenceEquals(sender, remote)) return;
                failed = true;
                RetryLookupLater();
                Changed();
            };
            remote.UriSource = url;
            return remote;
        }
    }

    internal void Update(Uri? picture)
    {
        NextLookup = Environment.TickCount64 + (picture == null ? 300_000 : 3_600_000);
        if (url == picture && !failed) return;
        url = picture;
        remote = null;
        failed = false;
        Changed();
    }

    internal void RetryLookupLater() => NextLookup = Environment.TickCount64 + 60_000;

    private void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Picture)));
}
