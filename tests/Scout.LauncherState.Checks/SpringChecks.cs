using Scout.Glass;

/// <summary>The table of movement: how soon each spring arrives and how far it goes past.</summary>
static class SpringChecks
{
    internal static void Run(Action<bool,string> check)
    {
        foreach (var (name, spring, ninety, past) in new[]
        {
            ("respuesta", Spring.Response, 0.088, 0.0), ("forma", Spring.Shape, 0.146, 0.001),
            ("líquido", Spring.Liquid, 0.190, 0.02), ("pieza flotante", Spring.Floating, 0.156, 0.03), ("ambiente", Spring.Ambient, 0.310, 0.0),
            ("widgets al abrir", Spring.Opening, 0.190, 0.002), ("de widgets a página", Spring.Page, 0.217, 0.0),
        })
        {
            double arrives = 0, highest = 0;
            for (double t = 0; t < 2; t += 0.0005)
            {
                double at = spring.At(t);
                if (arrives == 0 && at >= 0.9) arrives = t;
                highest = Math.Max(highest, at);
            }
            check(Math.Abs(arrives - ninety) < 0.006, $"{name}: llega al 90 % en {ninety * 1000:F0} ms ({arrives * 1000:F0})");
            check(highest - 1 <= past + 1e-9, $"{name}: no se pasa más de lo previsto ({highest - 1:P2})");
            check(Math.Abs(1 - spring.At(spring.Settle)) < 0.0015, $"{name}: al terminar ya no queda recorrido");
            check(Math.Abs(spring.Exit.Duration - spring.Duration * 0.75) < 1e-12 && spring.Exit.Bounce == 0, $"{name}: la salida es más corta y sin rebote");
        }
    }
}
