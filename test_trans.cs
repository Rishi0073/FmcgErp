using System;
using FmcgErp.Desktop.Services;
using FmcgErp.Domain;
using System.Threading.Tasks;

class Program
{
    static async Task Main()
    {
        var ta = await OnlineTransliterationService.TransliterateAsync("Mixture", DisplayLanguage.Tamil);
        var hi = await OnlineTransliterationService.TransliterateAsync("Balaji Simply Salted", DisplayLanguage.Hindi);
        var err = await OnlineTransliterationService.TransliterateAsync("123", DisplayLanguage.Hindi);
        Console.WriteLine($"TA: {ta}");
        Console.WriteLine($"HI: {hi}");
        Console.WriteLine($"ERR: {err}");
    }
}
