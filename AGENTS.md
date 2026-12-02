# C# conventions

Use explicit types in C#. Never use `var`, including in local declarations, `using`, `foreach`, `out` arguments, and tuple deconstruction.

# Logging

Always keep `Logger.LogFirstChance = true;` in every app's startup (Desktop, CLI, Web). Never set it to `false` or remove it, even to cut log noise: first-chance exception logs are needed to diagnose crashes.
