namespace StackDev.Core.Deploy;

/// <summary>What the server already has under the service name being created.</summary>
public enum ExistingKind
{
    /// <summary>No service of that name.</summary>
    None,
    /// <summary>A service that stackdev set up (it has its app folder or its .env).</summary>
    StackDev,
    /// <summary>A service with neither /var/www/&lt;service&gt; nor a .env of stackdev: installed by hand.</summary>
    Foreign,
}

/// <summary>
/// Decides what happens when «Crear API nueva» meets a service that already exists: nothing is replaced unless the person asked for it
/// and typed the service name. Pure, so every UI (and the tests) apply the same rules; the caller does the asking.
/// </summary>
public static class ReplaceGuard
{
    /// <summary>What the checkbox tells the person, shown next to it.</summary>
    public const string Explanation =
        "Rehace el servicio systemd, el .env (con copia de seguridad del anterior) y el sitio del servidor web (con copia). " +
        "No toca la base de datos, los uploads ni las copias de versiones anteriores. " +
        "El servicio se detiene y arranca con la próxima subida. " +
        "Si se regenera el .env se crean claves nuevas (clave JWT y contraseña del administrador): la clave JWT nueva cierra las sesiones abiertas.";

    /// <summary>Classifies the service from the facts of the server check (<c>service_exists</c>, <c>app_dir</c>, <c>env_file</c>).</summary>
    public static ExistingKind Classify(IReadOnlyDictionary<string, string> facts)
    {
        if (ServerReadiness.Fact(facts, "service_exists") != "yes") return ExistingKind.None;
        return ServerReadiness.Fact(facts, "app_dir") == "no" && ServerReadiness.Fact(facts, "env_file") == "no"
            ? ExistingKind.Foreign
            : ExistingKind.StackDev;
    }

    /// <summary>The other web server site that already answers to the domain (<c>domain_conflict</c>), or null.</summary>
    public static string? SiteConflict(IReadOnlyDictionary<string, string> facts) =>
        ServerReadiness.Fact(facts, "domain_conflict") is { Length: > 0 } site ? site : null;

    /// <summary>Whether the request really replaces: the box is checked and there is something to replace. Without a service, <c>--force</c> would only switch off the other checks.</summary>
    public static bool ShouldOverwrite(bool boxChecked, ExistingKind existing) => boxChecked && existing != ExistingKind.None;

    /// <summary>
    /// A service that exists but was not made by stackdev: what that means and the ways out. «Subir API» cannot use it
    /// (there is no app folder), so it has to be removed or replaced before stackdev can manage it.
    /// </summary>
    public static string ForeignExplanation(string service) =>
        $"«{service}» es un servicio instalado a mano: existe en systemd pero no tiene la carpeta /var/www/{service} ni el .env de stackdev, así que «Subir API» no puede usarlo. " +
        $"Hay que quitar ese servicio antes de crear el nuevo: en el servidor, «sudo systemctl disable --now {service}», borra /etc/systemd/system/{service}.service y ejecuta «sudo systemctl daemon-reload». " +
        "O marca «Reemplazar si el servicio ya existe» en las opciones avanzadas y stackdev lo detiene y lo rehace (con copia del anterior).";

    /// <summary>The text for the form when the service already exists and the box is off.</summary>
    public static string ExistsMessage(string service, ExistingKind existing) => existing switch
    {
        ExistingKind.Foreign => ForeignExplanation(service),
        ExistingKind.StackDev => $"Este servicio ya existe. Marca «Reemplazar si el servicio ya existe» o sube a él con «Subir API».",
        _ => "",
    };

    public static string ConflictMessage(string domain, string site) =>
        $"El dominio {domain} ya lo atiende otro sitio del servidor ({site}). Quítalo o usa otro dominio; si no, quedarían dos sitios para el mismo nombre.";

    /// <summary>
    /// The problem to show before anything is sent, or null when the request may go on.
    /// <paramref name="typedName"/> is what the person typed to confirm; it is only asked for when the request replaces something.
    /// </summary>
    public static string? Check(ProvisionRequest r, ExistingKind existing, string? siteConflict, string? typedName)
    {
        if (existing != ExistingKind.None && !r.Overwrite) return ExistsMessage(r.Service, existing);
        if (siteConflict is not null) return ConflictMessage(r.Domain, siteConflict);
        if (existing != ExistingKind.None && r.Overwrite && !string.Equals(typedName?.Trim(), r.Service, StringComparison.Ordinal))
            return $"Para reemplazar, escribe el nombre del servicio ({r.Service}).";
        return null;
    }
}
