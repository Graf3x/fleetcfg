using Fleetcfg;

if (args is ["--version"])
{
    Console.WriteLine(BuildInfo.Version);
    return 0;
}

Console.Error.WriteLine("usage: fleetcfg --version");
return 2;
