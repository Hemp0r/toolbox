using Toolbox.Dokumente;
using Toolbox.Module;

// Der Kern startet das Modul ohne Argumente, das Modul sein Rechenprogramm immer mit mindestens einem.
return args.Length > 0 ? Worker.Run(args) : await ModuleProgram.RunAsync(new DokumenteModule());
