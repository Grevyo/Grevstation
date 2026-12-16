using System.ServiceProcess;
using Grevstation.InstallHelper;

// Under the Service Control Manager there are no arguments. Every command-line mode is either a
// one-time elevated (un)registration, or the unelevated removal request used by Grevstation's
// uninstaller.
if (args.Length == 0)
{
    ServiceBase.Run(new HelperService());
    return 0;
}

return await HelperCommandLine.RunAsync(args);
