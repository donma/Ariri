using Ariri.Migration;

// Ariri migration & maintenance tool.
//   export   : Azure Table storage -> SQLite + manifest (source stays read-only)
//   verify   : integrity + manifest hash verification of an imported database
//   backup   : online consistent snapshot of a live SQLite database (includes WAL state)
//   restore  : restore drill from a backup with full integrity_check
return await Tool.RunAsync(args);

internal static class Tool
{
    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0)
        {
            Usage();
            return 1;
        }

        try
        {
            return args[0].ToLowerInvariant() switch
            {
                "export" => await RunExportAsync(args).ConfigureAwait(false),
                "verify" => RunVerify(args),
                "backup" => RunBackup(args),
                "restore" => RunRestore(args),
                _ => Unknown(args[0]),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"fatal: {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> RunExportAsync(string[] args)
    {
        string? connectionString = null;
        string? database = null;
        string? manifest = null;
        string? prefix = null;

        for (var i = 1; i < args.Length - 1; i += 2)
        {
            switch (args[i])
            {
                case "--connection-string":
                case "--cs":
                    connectionString = Environment.ExpandEnvironmentVariables(args[i + 1]);
                    break;
                case "--out":
                case "--db":
                    database = args[i + 1];
                    break;
                case "--manifest":
                    manifest = args[i + 1];
                    break;
                case "--prefix":
                    prefix = args[i + 1];
                    break;
            }
        }

        if (string.IsNullOrEmpty(connectionString) || string.IsNullOrEmpty(database))
        {
            Console.Error.WriteLine("export requires --connection-string <cs> --out <db> [--manifest <file>] [--prefix <name>]");
            return 1;
        }

        return await Export.RunAsync(new Export.Options
        {
            ConnectionString = connectionString,
            DatabasePath = database,
            ManifestPath = manifest,
            TablePrefix = prefix,
        }, CancellationToken.None).ConfigureAwait(false);
    }

    private static int RunVerify(string[] args)
    {
        string? database = null;
        string? manifest = null;
        for (var i = 1; i < args.Length - 1; i += 2)
        {
            if (args[i] is "--db" or "--out")
            {
                database = args[i + 1];
            }
            else if (args[i] == "--manifest")
            {
                manifest = args[i + 1];
            }
        }

        if (string.IsNullOrEmpty(database))
        {
            Console.Error.WriteLine("verify requires --db <path> [--manifest <file>]");
            return 1;
        }

        return Verify.Run(database, manifest, Console.Out);
    }

    private static int RunBackup(string[] args)
    {
        string? source = null;
        string? target = null;
        for (var i = 1; i < args.Length - 1; i += 2)
        {
            if (args[i] is "--db" or "--from")
            {
                source = args[i + 1];
            }
            else if (args[i] is "--out" or "--to")
            {
                target = args[i + 1];
            }
        }

        if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(target))
        {
            Console.Error.WriteLine("backup requires --from <live.db> --to <snapshot.db>");
            return 1;
        }

        return Backup.Run(source, target, Console.Out);
    }

    private static int RunRestore(string[] args)
    {
        string? source = null;
        string? target = null;
        for (var i = 1; i < args.Length - 1; i += 2)
        {
            if (args[i] is "--from" or "--backup")
            {
                source = args[i + 1];
            }
            else if (args[i] is "--to" or "--db")
            {
                target = args[i + 1];
            }
        }

        if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(target))
        {
            Console.Error.WriteLine("restore requires --from <snapshot.db> --to <live.db>");
            return 1;
        }

        return Backup.Restore(source, target, Console.Out);
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"unknown command '{command}'");
        Usage();
        return 1;
    }

    private static void Usage()
    {
        Console.WriteLine("""
            Ariri migration & maintenance tool

              export  --connection-string <azure-cs> --out <db> [--manifest <file>] [--prefix <name>]
                      Enumerates all tables, exports every row into a fresh SQLite database and
                      optionally writes a per-key canonical hash manifest. The source is never written.

              verify  --db <db> [--manifest <file>]
                      quick_check, foreign_key_check, orphan scan and (with a manifest) full hash
                      verification of every imported row.

              backup  --from <live.db> --to <snapshot.db>
                      Online consistent snapshot via the SQLite backup API; WAL contents included.

              restore --from <snapshot.db> --to <live.db>
                      Restore drill: copies a backup onto a path and runs integrity_check.
            """);
    }
}