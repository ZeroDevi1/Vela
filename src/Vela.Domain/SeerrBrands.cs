namespace Vela.Domain;

public enum SeerrBrandKind { Studio, Network }
/// <summary>Android 固定分类入口；ID 和名称来自 SeerrCatalog，不代表本用户已有可用资源。</summary>
public sealed record SeerrBrand(SeerrBrandKind Kind, int Id, string Name, Uri Logo)
{
    public static IReadOnlyList<SeerrBrand> All { get; } = Array.AsReadOnly(new SeerrBrand[]
    {
        new(SeerrBrandKind.Studio, 2, "Disney", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,ffffff,bababa)/wdrCwmRnLFJhEoH8GSfymY85KHT.png")),
        new(SeerrBrandKind.Studio, 127928, "20th Century Studios", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,ffffff,bababa)/h0rjX5vjW5r8yEnUBStFarjcLT4.png")),
        new(SeerrBrandKind.Studio, 34, "Sony Pictures", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,ffffff,bababa)/GagSvqWlyPdkFHMfQ3pNq6ix9P.png")),
        new(SeerrBrandKind.Studio, 174, "Warner Bros. Pictures", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,ffffff,bababa)/ky0xOc5OrhzkZ1N6KyUxacfQsCk.png")),
        new(SeerrBrandKind.Studio, 33, "Universal", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,ffffff,bababa)/8lvHyhjr8oUKOOy2dKXoALWKdp0.png")),
        new(SeerrBrandKind.Studio, 4, "Paramount", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,ffffff,bababa)/fycMZt242LVjagMByZOLUGbCvv3.png")),
        new(SeerrBrandKind.Studio, 3, "Pixar", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,ffffff,bababa)/1TjvGVDMYsj6JBxOAkUHpPEwLf7.png")),
        new(SeerrBrandKind.Studio, 521, "Dreamworks", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,ffffff,bababa)/kP7t6RwGz2AvvTkvnI1uteEwHet.png")),
        new(SeerrBrandKind.Studio, 420, "Marvel Studios", new Uri("ms-appx:///Assets/seerr-logos/marvel_studios.svg")),
        new(SeerrBrandKind.Studio, 9993, "DC", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,0078F0,0078F0)/2Tc1P3Ac8M479naPp1kYT3izLS5.png")),
        new(SeerrBrandKind.Studio, 41077, "A24", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,ffffff,bababa)/1ZXsGaFPgrgS6ZZGS37AqD5uU12.png")),
        new(SeerrBrandKind.Network, 213, "Netflix", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,E50914,E50914)/wwemzKWzjKYJFfCeiB57q3r4Bcm.png")),
        new(SeerrBrandKind.Network, 2739, "Disney+", new Uri("ms-appx:///Assets/seerr-logos/disney_plus.svg")),
        new(SeerrBrandKind.Network, 1024, "Prime Video", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,00A8E1,00A8E1)/ifhbNuuVnlwYy5oXA5VIb2YR8AZ.png")),
        new(SeerrBrandKind.Network, 2552, "Apple TV+", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,ffffff,bababa)/4KAy34EHvRM25Ih8wb82AuGU7zJ.png")),
        new(SeerrBrandKind.Network, 453, "Hulu", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,1CE783,1CE783)/pqUTCleNUiTLAVlelGxUgWn1ELh.png")),
        new(SeerrBrandKind.Network, 49, "HBO", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,ffffff,bababa)/tuomPhY2UtuPTqqFnKMVHvSb724.png")),
        new(SeerrBrandKind.Network, 4353, "Discovery+", new Uri("ms-appx:///Assets/seerr-logos/discovery_plus.svg")),
        new(SeerrBrandKind.Network, 2, "ABC", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,ffffff,bababa)/ndAvF4JLsliGreX87jAc9GdjmJY.png")),
        new(SeerrBrandKind.Network, 19, "FOX", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,ffffff,bababa)/1DSpHrWyOORkL9N2QHX7Adt31mQ.png")),
        new(SeerrBrandKind.Network, 359, "Cinemax", new Uri("ms-appx:///Assets/seerr-logos/cinemax.svg")),
        new(SeerrBrandKind.Network, 174, "AMC", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,ffffff,bababa)/pmvRmATOCaDykE6JrVoeYxlFHw3.png")),
        new(SeerrBrandKind.Network, 67, "Showtime", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,D0021B,D0021B)/Allse9kbjiP6ExaQrnSpIhkurEi.png")),
        new(SeerrBrandKind.Network, 318, "Starz", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,ffffff,bababa)/8GJjw3HHsAJYwIWKIPBPfqMxlEa.png")),
        new(SeerrBrandKind.Network, 71, "The CW", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,ffffff,bababa)/ge9hzeaU7nMtQ4PjkFlc68dGAJ9.png")),
        new(SeerrBrandKind.Network, 6, "NBC", new Uri("ms-appx:///Assets/seerr-logos/nbc.svg")),
        new(SeerrBrandKind.Network, 16, "CBS", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,ffffff,bababa)/nm8d7P7MJNiBLdgIzUK0gkuEA4r.png")),
        new(SeerrBrandKind.Network, 4330, "Paramount+", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,0064FF,0064FF)/fi83B1oztoS47xxcemFdPMhIzK.png")),
        new(SeerrBrandKind.Network, 4, "BBC One", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,ffffff,bababa)/mVn7xESaTNmjBUyUtGNvDQd3CT1.png")),
        new(SeerrBrandKind.Network, 56, "Cartoon Network", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,ffffff,bababa)/c5OC6oVCg6QP4eqzW6XIq17CQjI.png")),
        new(SeerrBrandKind.Network, 80, "Adult Swim", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,ffffff,bababa)/9AKyspxVzywuaMuZ1Bvilu8sXly.png")),
        new(SeerrBrandKind.Network, 13, "Nickelodeon", new Uri("https://image.tmdb.org/t/p/w780_filter(duotone,FF6700,FF6700)/ikZXxg6GnwpzqiZbRPhJGaZapqB.png")),
        new(SeerrBrandKind.Network, 3353, "Peacock", new Uri("ms-appx:///Assets/seerr-logos/peacock.svg")),
    });
}
