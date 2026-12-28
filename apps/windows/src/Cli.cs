using System;

namespace Conflictz
{
    public enum Command { Merge, Welcome, Doctor, Help, Version, Install, Uninstall }

    /// <summary>Command line contract shared with every git client that launches the app.</summary>
    public sealed class Cli
    {
        public Command Command;
        public string Base, Current, Incoming, Result;
        /// <summary>One conflicted file was given; the sides come from the git index or from its markers.</summary>
        public bool SingleFile;
        public string Repo, Title, CurrentLabel, IncomingLabel;
        public bool ReadOnly, NoBackup;

        public const string Usage = @"conflictz - visual Git merge conflict resolution

USAGE:
  conflictz --current <path> --incoming <path> --result <path> [--base <path>] [options]
  conflictz --file <path> | <path>
  conflictz [--settings]
  conflictz --install | --uninstall
  conflictz doctor
  conflictz --help | --version

ARGUMENTS:
  --base <path>            Common ancestor file (optional)
  --current <path>         Current side file (alias: --local)
  --incoming <path>        Incoming side file (alias: --remote)
  --result <path>          Output file (alias: --merged)
  --file <path>            Single conflicted file; the result is written back to it

OPTIONS:
  --repo <path>            Repository path
  --title <text>           Window title
  --current-label <text>   Label for the current side
  --incoming-label <text>  Label for the incoming side
  --readonly               Open for inspection only
  --no-backup              Never write a backup, whatever the preference says
  --wait, --log-level <x>  Accepted for compatibility

EXIT CODES:
  0  result saved with every conflict resolved
  1  canceled, or saved with conflicts left
  2  invalid arguments
  3  read failure";

        public static Cli Parse(string[] args)
        {
            var cli = new Cli();
            foreach (string arg in args)
            {
                if (arg == "--help" || arg == "-h") return new Cli { Command = Command.Help };
                if (arg == "--version" || arg == "-V") return new Cli { Command = Command.Version };
            }
            if (args.Length > 0 && args[0] == "doctor") return new Cli { Command = Command.Doctor };
            if (args.Length > 0 && args[0] == "--install") return new Cli { Command = Command.Install };
            if (args.Length > 0 && args[0] == "--uninstall") return new Cli { Command = Command.Uninstall };
            if (args.Length == 0 || Array.IndexOf(args, "--settings") >= 0) return new Cli { Command = Command.Welcome };

            string file = null;
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                string Value()
                {
                    if (++i >= args.Length) throw new ArgumentException("missing value for " + arg);
                    return args[i];
                }
                switch (arg)
                {
                    // Fork passes --base "" when both sides created the file.
                    case "--base": cli.Base = Value(); if (cli.Base.Trim().Length == 0) cli.Base = null; break;
                    case "--current": case "--local": cli.Current = Value(); break;
                    case "--incoming": case "--remote": cli.Incoming = Value(); break;
                    case "--result": case "--merged": cli.Result = Value(); break;
                    case "--file": file = Value(); break;
                    case "--repo": cli.Repo = Value(); break;
                    case "--title": cli.Title = Value(); break;
                    case "--current-label": cli.CurrentLabel = Value(); break;
                    case "--incoming-label": cli.IncomingLabel = Value(); break;
                    case "--log-level": Value(); break;
                    case "--readonly": cli.ReadOnly = true; break;
                    case "--no-backup": cli.NoBackup = true; break;
                    case "--wait": break;
                    default:
                        if (arg.StartsWith("-") || file != null) throw new ArgumentException($"unknown argument '{arg}'");
                        file = arg;
                        break;
                }
            }
            if (file != null)
            {
                if (cli.Base != null || cli.Current != null || cli.Incoming != null || cli.Result != null)
                    throw new ArgumentException("--file cannot be combined with --base/--current/--incoming/--result");
                cli.Result = file;
                cli.SingleFile = true;
                return cli;
            }
            if (cli.Current == null) throw new ArgumentException("missing required argument --current (or --local)");
            if (cli.Incoming == null) throw new ArgumentException("missing required argument --incoming (or --remote)");
            if (cli.Result == null) throw new ArgumentException("missing required argument --result (or --merged)");
            return cli;
        }
    }
}
