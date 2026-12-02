namespace JobHunter.Domain;

public enum RemoteScope
{
    Unknown = 0,
    Worldwide = 1,
    GlobalTimezones = 2,
    Latam = 3,
    Americas = 4,
    Europe = 5,
    Apac = 6,
    CountrySpecific = 7
}

public enum FitVerdict
{
    Skip = 0,
    Stretch = 1,
    GoodFit = 2,
    StrongFit = 3
}

public enum SeniorityLevel
{
    Unknown = 0,
    Intern = 1,
    Junior = 2,
    Mid = 3,
    Senior = 4,
    Staff = 5,
    Lead = 6
}
