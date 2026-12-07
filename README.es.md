# stackdev

**Español** · [English](README.md)

Una sola herramienta para levantar un proyecto full-stack en local (base de datos, API, web y emulador) y publicar su API en tu propio servidor por SSH, sin abrir una terminal. Nació para **API .NET + web Angular + app Flutter + Postgres en Docker** y crece hacia otros lenguajes.
Se usa como ventana (WPF, Windows) o como línea de comandos que se instala como *herramienta global de .NET*.

> **Estado:** en uso diario en Windows. Hay una primera ventana multiplataforma (`dotnet run --project src/StackDev.App`, Avalonia) que corre en Windows, Linux y macOS y por ahora solo maneja la API y la web locales. La ruta completa está en el [plan](README.md#roadmap) (en inglés).

## Capturas

![El panel con todos los servicios corriendo](docs/images/panel.png)

| Puerto ocupado | Teléfonos por Wi-Fi | Subir la API |
|---|---|---|
| ![Se detecta un puerto ocupado antes de iniciar](docs/images/busy-port.png) | ![Teléfono encontrado en la red](docs/images/phones.png) | ![Subiendo una API a tu propio servidor](docs/images/deploy.png) |

## Descarga

Baja `stackdev-gui-<versión>-win-x64.exe` del [último release](https://github.com/davidtriminio/stackdev/releases/latest) y ejecútalo. Ya incluye .NET, así que no hay que instalar nada más (pesa unos 73 MB). Necesita Windows 10 u 11 (64 bits); la terminal integrada usa Microsoft Edge WebView2, que viene con Windows 11 y con Edge en Windows 10.

El archivo aún no está firmado, así que Windows SmartScreen puede mostrar «Windows protegió su equipo». Elige *Más información* y luego *Ejecutar de todas formas*. Si prefieres no confiar en un ejecutable, el código fuente está en este repositorio y puedes compilarlo tú.

Abre la carpeta de tu proyecto y pulsa *Levantar todo*.

## Requisitos

- Windows 10/11 · .NET SDK 10 (`dotnet --list-sdks` debe mostrar `10.x`)
- Para el resto: Docker Desktop, Android SDK, Flutter, pnpm/npm

## Compilar y probar

```powershell
git clone https://github.com/davidtriminio/stackdev
cd stackdev
dotnet test                                   # tests del núcleo
dotnet run --project src/StackDev.Cli -- config C:\ruta\al\proyecto
```

## Instalar como herramienta (`stackdev`)

```powershell
dotnet pack src/StackDev.Cli -c Release                        # genera .\nupkg\stackdev.<versión>.nupkg
dotnet tool install  -g stackdev --add-source .\nupkg          # primera vez
dotnet tool update   -g stackdev --add-source .\nupkg          # después de cambios
dotnet tool uninstall -g stackdev                              # quitarla
```

## Uso

`stackdev` (sin argumentos) abre el **panel en vivo**: estado de Postgres, API, web, emulador y app, que se actualiza solo.
Ahí puedes:

- escribir un **código** y Enter (`a1`, `w1`, `d5`, `1` = levantar todo…; varios separados por espacio: `d1 a1 w1`),
- pulsar **Enter o ↓** para el **menú con flechas** (agrupado por sección),
- `?` lista de códigos · `c` condiciones del dispositivo (selección múltiple) · `k` consola de comandos · `g` configuración · `p` cambiar de proyecto · `q` salir (pregunta si detener todo).

**Ctrl+C** cancela solo lo que esté corriendo y vuelve al panel.

Opciones comunes: `-p <ruta>` (proyecto), `--avd <nombre>`, `--modo debug|profile|release`, `--args-extra "..."`, `--misma-ventana`, `--no-centrar`, `-y` (contesta sí a todo).

### Comandos sin interfaz (scripts)

| Comando | Qué hace |
|---|---|
| `stackdev up` / `down` / `check` | Levantar todo / detener todo / tests y análisis (código de salida ≠ 0 si algo falla) |
| `stackdev api start\|stop\|restart\|test\|build\|open\|logs\|logs-tab` | API |
| `stackdev web start\|stop\|test\|build\|open\|install\|logs\|logs-tab` | Web |
| `stackdev db start\|stop\|psql\|logs\|backup\|restore [--archivo X]\|recreate` | Postgres |
| `stackdev db import-sqlite [--base X] [--si]` | Lleva tu base SQLite local y tus uploads al servidor (lo mismo que «Importar mi base SQLite y archivos»). `--si` solo contesta la pregunta de confirmación: la copia de seguridad del servidor se hace siempre |
| `stackdev emu start [--avd X] [--cold]\|stop\|switch\|kill\|cold` | Emulador |
| `stackdev app run\|stop\|analyze\|test\|format\|gen\|pub-get\|clean\|mode` | Flutter |
| `stackdev run "<comando>" --in api\|web\|movil\|raiz\|<carpeta>` | Cualquier comando en una carpeta (con las variables de la API si corresponde) |
| `stackdev tarea ["nombre"]` | Tarea de `dev-menu.json` (sin nombre: lista) |
| `stackdev cond [3 13 17]` | Condiciones del dispositivo (`0` restablece; sin números lista) |
| `stackdev status` | Estado una vez, sin panel |
| `stackdev logs api\|web\|db [-n 40] [-f]` | Últimas líneas del log |
| `stackdev detectar [ruta] [--guardar]` | Detecta y (opcional) crea `dev-menu.json`. Reconoce .NET, Angular y Flutter, y con perfiles JSON Node (Nest, Express, Fastify, Next, Nuxt, SvelteKit, Vite…) y Python (Django, FastAPI, Flask); los perfiles propios van en `%APPDATA%\stackdev\profiles\` (ver `CONTRIBUTING.md`) |
| `stackdev config [ruta]` | Muestra cómo se lee `dev-menu.json` |
| `stackdev estado` | Muestra dónde se guarda el estado personal, el último proyecto y el último emulador |

Códigos de salida: 0 bien · 1 falló · 2 uso incorrecto · 130 cancelado.

### Logs

API y web corren ocultas y escriben en `%APPDATA%\stackdev\logs\<proyecto>\api.log` / `web.log`. Se ven en el panel (última línea), con la acción «Ver logs aquí» (`a7`/`w7`, Ctrl+C para volver) o en una pestaña de Windows Terminal que sigue el log (`a8`/`w8`). `flutter run` conserva su propia pestaña.
Dónde se abren las pestañas lo decide `"terminal"` en `dev-menu.json`: `"auto"` (Windows Terminal si existe), `"wt"` o `"ventana"`.

Sin `[ruta]`: la carpeta actual si parece un proyecto (`.git`, `dev-menu.json`, `*.sln`, `pubspec.yaml`…), si no el último proyecto usado (pregunta), si no pide la ruta.

## Versión con ventana (`stackdev-gui`)

La misma lógica con interfaz gráfica (WPF, tema oscuro): tarjetas por servicio con su estado en vivo y sus botones, **Levantar todo / Verificar / Detener todo**, salida en un panel con colores, condiciones del dispositivo como opciones marcables, consola de comandos y configuración. «Cancelar acción» detiene lo que esté corriendo.

```powershell
dotnet run --project src/StackDev.Gui                     # probar
dotnet publish src/StackDev.Gui -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish\selfcontained
publish\selfcontained\stackdev-gui.exe C:\ruta\al\proyecto   # la ruta es opcional
```

Es el mismo archivo del release: un solo `.exe` autocontenido, de unos 73 MB. Con `--self-contained false` (y sin la compresión) sale un archivo mucho más pequeño, pero necesita el runtime de escritorio de .NET 10 instalado.

Sin ruta abre la carpeta actual si parece un proyecto, o el último usado, o muestra el selector. Comparte con la versión de consola el estado (`%APPDATA%\stackdev`) y `dev-menu.json`.

## Puertos, teléfonos y proyectos movidos

- **Varias interfaces web** (por ejemplo administración y sitio público). La detección encuentra todos los frontends (carpetas separadas, o varias aplicaciones de un mismo workspace de Angular, cada una con `ng serve <nombre>`; Angular y los perfiles de web), deja el sitio público como principal y agrega los demás a `web.apps` con su carpeta, su comando de inicio y un puerto libre (`{ "name": "Administración", "folder": "admin", "url": "http://localhost:4201", "start": "pnpm start --port 4201" }`; `web.name` nombra la principal). Una app sin `start` se da por levantada por el comando de la web. Cada una arranca oculta con su propio log (`web-1.log`…). La web cuenta como «corriendo» solo cuando todas responden, *Levantar todo* pregunta cuál abrir (una, todas o ninguna) y la tarjeta Web tiene un botón *Abrir …* por interfaz. Un proyecto ya configurado las recibe con el botón *Buscar más interfaces* de esa tarjeta: vuelve a detectar y agrega solo lo que falta, tras preguntarte. Los puertos de las interfaces extra no se revisan antes de iniciar, solo el principal.
- **Puerto ocupado.** Antes de iniciar la API o la web se revisa su puerto. Si lo tiene otro proceso, un contenedor, otro proyecto o una reserva de Windows, te dice quién y eliges: el siguiente puerto libre (se guarda en la configuración), uno que escribas, cerrar el proceso o usarlo tal cual. `dotnet run` y el servidor de la web siguen el puerto elegido. Si el proxy de la web apunta a otro puerto de la API, se arranca con una copia temporal guardada en `%APPDATA%\stackdev\proxy\`; tus archivos no se tocan.
- **Servicios que hacen una pregunta.** La API y la web corren ocultas y no pueden contestar, por ejemplo, el *«¿borrar node_modules? (Y/n)»* de pnpm. La tarjeta pasa a *ESPERA TU RESPUESTA*, muestra la pregunta y ofrece seguir en una terminal.
- **App móvil.** Al ejecutarla pregunta con qué API habla: la de este PC, la de tu servidor (`deployment.domain`) o una dirección escrita. Si ya pones `API_BASE_URL` en `mobile.argsRun` no pregunta.
- **Teléfonos por Wi-Fi (Android 11+).** «Conectar teléfono por red» tiene la opción *Buscar en la red*, que los encuentra por mDNS sin escribir IP ni puerto. Para emparejar, deja abierta en el teléfono la ventana *Vincular con código* y escribe solo los seis dígitos. No funciona en redes que aíslan a los dispositivos (Wi-Fi de invitados) ni con algunas VPN.
- **¿Cambiaste de nombre o moviste la carpeta?** En la lista de proyectos, *Reubicar…* lleva la configuración y el historial a la carpeta nueva, y *Copiar config…* copia la configuración de un proyecto a otro (también al abrir uno que aún no tiene).

## Estado personal

Va en `%APPDATA%\stackdev\` (no en el repo): último proyecto, último emulador, historial de comandos, condiciones del dispositivo y respaldos de la base de datos.

## `dev-menu.json`

Va en la raíz de cada proyecto; hay un ejemplo completo en [`examples/dev-menu.json`](examples/dev-menu.json). Se pueden agregar campos nuevos (se conservan al guardar). Cada sección es opcional: si falta, esa parte no aparece.

| Sección | Campos |
|---|---|
| `name` | Nombre del proyecto |
| `postgres` | `container`, `image`, `port`, `user`, `password`, `database`, `volume` (vacío = sin volumen con nombre) |
| `api` | `folder`, `url`, `open` (ruta que se abre en el navegador, p. ej. `/scalar`), `env`, `start`, `test`, `build` |
| `web` | `folder`, `url`, `start`, `test`, `build`, `install`, `name`, `apps` (otras interfaces: `[{ "name", "url", "folder", "start", "install" }]`; los tres últimos son opcionales) |
| `mobile` | `folder`, `androidSdk`, `avd`, `argsRun`, `parse`, `test`, `format`, `generate` |
| `startAll` | Orden de "levantar todo": `postgres`, `api`, `web`, `emulador` |
| `tasks` | Lista de `{ name, folder, command }` |

- Las rutas son relativas a la raíz del repo; los comandos corren en la `folder` de su componente.
- `api.env` aplica a la API **y a cualquier comando dentro de la carpeta de la API** (así `dotnet ef` funciona sin preparar nada).
- `{?Texto}` dentro de un comando pide un valor al ejecutar la tarea; si se deja vacío, se cancela.
- Si editas el archivo, la herramienta lo recarga sola.

## Estructura

```
src/StackDev.Core   lógica (sin interfaz): configuración, detección, procesos, Docker, emulador, orquestación
src/StackDev.Cli    comandos y pantalla de consola (Spectre.Console)
src/StackDev.Gui    ventana (WPF)
tests/StackDev.Core.Tests   xUnit
```

## Servidores y despliegue de la API

Sección **Servidor** de la ventana. Todo corre por SSH desde tu PC y no depende de scripts instalados en el servidor.

| Acción | Qué hace |
|---|---|
| **Verificar y probar** | La primera vez muestra la huella SSH del servidor para que la compares; desde ahí solo se conecta si coincide (`known_hosts` propio, `StrictHostKeyChecking=yes`). |
| **Actualizar API** | El camino corto cuando la API ya está arriba: una sola pregunta y sube el código nuevo (el servidor lo cambia, comprueba que arranque y vuelve a la anterior si no). Solo si lo marcas, lleva también tu base SQLite y tus archivos (pide escribir el nombre del servicio). No revisa el servidor ni las variables: para eso está «Subir API». |
| **Subir API** | Publica el proyecto web que detecta en la solución, revisa que no lleve archivos sensibles (`.env`, `appsettings.Development.json`, `.pdb`, claves, bases locales), pide confirmación escribiendo el nombre del servicio, sube un paquete con SHA-256, guarda una copia de la versión actual, reemplaza, espera a que el servicio esté sano y, si no lo está, vuelve solo a la versión anterior. |
| **Crear API nueva** | Crea usuario, carpetas, `.env` con secretos generados, servicio systemd, sitio de Apache o Nginx, firewall, SELinux y certificado HTTPS. |
| **Variables (.env)** | Edita el `.env` del servidor con los secretos ocultos; guarda copia y, si el servicio no arranca con los valores nuevos, restaura el anterior. |
| **Base de datos (scripts SQL)** | Sube una carpeta de archivos `.sql` y los aplica por orden de nombre a la base PostgreSQL de la API, con el usuario de esa base (la base y el usuario se leen de la cadena de conexión del `.env`). Para crear las tablas la primera vez, sin copiar scripts a mano. |
| **Importar datos de mi base local** | Elige tablas de tu Postgres en Docker (usuarios y clientes vienen marcadas; «Casi todo» marca todas menos el historial de migraciones, los mensajes pendientes y los tokens de sesión, y hay una casilla por esquema), confirmas escribiendo el nombre del servicio y se copian al servidor como INSERTs que no tocan filas existentes. El volcado temporal se borra aquí y en el servidor. |
| **Importar mi base SQLite y archivos** | Solo si el proyecto usa SQLite y el servicio ya existe. Detecta tu base (muestra archivo, tamaño y fecha; puedes elegir otra), hace una copia consistente sin tocar el original (`VACUUM INTO`, sin `sqlite3.exe`), cuenta por tabla las filas con tu dirección local (`api.url`, p. ej. `http://localhost:5044`) y las reescribe a `https://<dominio>` solo en la copia, hasta no dejar ningún «localhost». Sube también la carpeta de uploads (sin sobrescribir lo que ya esté), todo por la misma conexión SSH. Muestra la última migración de EF Core y los avisos (usuarios y claves vienen de tu base; `Admin__Password` deja de usarse), pide escribir el nombre del servicio, guarda copia de la base del servidor, la reemplaza (sin `-wal`/`-shm`, con el dueño del servicio) y, si algo falla, restaura la anterior y quita los uploads añadidos. Al final comprueba la API y te da la dirección de una imagen importada. La copia temporal se borra siempre. |
| **Cambiar dominio** | Mueve una API que ya funciona a otro dominio: comprueba DNS y puertos, avisa si otro sitio ya atiende ese dominio, rehace el sitio del servidor web (con copia), pide el certificado nuevo y lo anota en el proyecto. No toca la API, su base ni su `.env`. |
| **Dar rol de administrador** | Da el rol Administrator a un usuario ya registrado, por correo. |
| **Versiones anteriores** | Vuelve a cualquiera de las últimas versiones guardadas (se conservan 5). |

Requisitos en el servidor: el usuario SSH con `sudo` sin contraseña, `rsync` (recomendado) y el runtime de ASP.NET Core de la versión del proyecto.

En `dev-menu.json` el proyecto se enlaza con una sección `deployment`:

```json
"deployment": { "server": "a1b2c3d4", "service": "mi-api", "dll": "Mi.Api.dll", "domain": "mi-api.midominio.com", "project": "src/Mi.Api/Mi.Api.csproj" }
```

La lista de servidores se guarda cifrada (DPAPI) en `%APPDATA%\stackdev`, nunca en el repositorio. Los secretos no se escriben en ningún registro.

Prueba del script remoto (Linux, WSL o Git Bash): `bash tests/remote/remote-script.test.sh`.

### Archivos de versiones anteriores

Los servidores, las credenciales de prueba y los `dev-menu.json` guardados con claves en español (`nombre`, `usuario`, `clave`, `despliegue`…) se leen igual; al guardar se reescriben con las claves actuales en inglés.

### Asistente «Subir al servidor»

Elige el servidor, confirma su huella la primera vez, detecta la API del proyecto y revisa qué APIs ya hay instaladas en el servidor. Si hay alguna, la eliges (★ marca la que parece ser esta); si no hay ninguna, te guía para crear una nueva (proxy Apache/Nginx, HTTPS y servicio) y luego la sube.

### Crear una API nueva sin saber qué falta

Antes de crear nada, el asistente revisa el servidor y muestra una lista: servidor web (Apache/Nginx), runtime de ASP.NET Core que necesita tu proyecto, certbot, DNS del dominio, espacio en disco y si el nombre ya existe. Lo que se puede instalar con el gestor de paquetes del servidor (dnf, yum o apt) se instala con un botón; lo demás se explica con el comando para hacerlo a mano. El formulario de creación pide solo servicio, dominio, base de datos y HTTPS; el resto está en «Opciones avanzadas».

Si el servicio de tu proyecto aún no existe, «Subir API» lo detecta antes de compilar y ofrece crearlo y seguir con la subida. Los archivos de desarrollo del publish (`appsettings.Development.json`, `.pdb`) se dejan fuera sin preguntar; llaves, `.env` y bases de datos sí piden confirmación.

Para no depender de la consola: la dirección pública viene resuelta con una dirección gratuita (`servicio.IP.sslip.io`) que ya apunta al servidor, el correo del certificado es opcional, la base de datos se elige según los paquetes y la cadena de conexión de tu proyecto, y se comprueba que los puertos 80 y 443 respondan desde internet. Si el certificado queda pendiente, la app explica el motivo (DNS, proxy o reglas de red de la nube) y ofrece «reintentar» cuando lo resuelvas.

### Claves y base de datos de cada API

- Con PostgreSQL en el mismo servidor, deja vacía la cadena de conexión: StackDev instala PostgreSQL si falta y crea un usuario (`<api>_app`) y una base de datos propios de esa API, con una clave aleatoria.
- Todas las claves que genera (base de datos, administrador, clave JWT, variables que faltaban) se guardan cifradas en la sección «Credenciales» del proyecto, con el nombre «`<api> @ <servidor>` · …». En el servidor solo viven en el `.env` de la API.
- Si la API no arranca por variables que faltan, StackDev las detecta en el registro del servicio, crea las que son claves, y para el resto (correo, pagos…) te da los pasos para ponerlas en «Variables (.env)».

### Comprobar y poner en marcha

El botón principal de la tarjeta del servidor abre **una sola ventana** (la pantalla de atrás se desenfoca) con los pasos: servidor, configuración de la API, arranque y comprobación final. Si falta algo, las preguntas salen dentro de la misma ventana: las claves y la base de datos se crean solas, y los valores que solo tú sabes se escriben ahí mismo. Al terminar muestra dónde corre la API (dirección y servidor) y la tarjeta lo deja visible. «Subir API» usa la misma ventana. El resto de acciones (variables, versiones anteriores, detener…) están en «Más acciones».

### Direcciones y pruebas

El botón «Direcciones y pruebas» muestra en una sola ventana todas las direcciones del proyecto: la API y la web locales (las de `dev-menu.json`, con su estado) y la API del servidor (`https://…`). Cada una tiene **Abrir** (elige entre las páginas que existen: documentación, salud, principal), **Probar** (qué responde, con código y tiempo) y **Copiar dirección**.
