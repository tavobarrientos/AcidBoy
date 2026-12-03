using SkiaSharp.Views.Maui.Controls.Hosting;

namespace AcidBoy.Mobile;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .UseSkiaSharp()
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("OpenSans-Regular.ttf", Theme.Font);
                fonts.AddFont("OpenSans-Semibold.ttf", Theme.FontBold);
            });
        return builder.Build();
    }
}
