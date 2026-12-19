# Roblox Manager Ultimate

Gestor de escritorio para Windows 10/11 (x64) que detecta las instancias de Roblox, aplica **límites reales de RAM y CPU por instancia** con Windows Job Objects, monitoriza GPU/VRAM/FPS y funciona como **gestor de cuentas**: inicias sesión una vez por cuenta (login oficial de roblox.com), la sesión se guarda cifrada y puedes jugar con cualquier cuenta, o con varias a la vez, sin volver a iniciar sesión.

> Proyecto independiente: no está afiliado a Roblox Corporation ni lo respalda. «Roblox» es una marca de Roblox Corporation.

**[⬇ Descargar la última versión (instalador para Windows)](https://github.com/Manekkos/Roblox-Manager-Ultimate/releases/latest)**

> **English:** the app is available in Spanish and English. The installer asks for your language, and you can change it at any time in **Settings → Idioma · Language** (the choice is saved and used every time you open the app). [Download the latest version](https://github.com/Manekkos/Roblox-Manager-Ultimate/releases/latest).

## Contenido

| Ruta | Descripción |
|---|---|
| `RobloxManagerUltimate.sln` | Solución |
| `src/RobloxManager.Core` | Win32/Job Objects, detección de procesos, límites, GPU (PDH + DXGI + NVML), FPS (ETW), API pública de Roblox, DPAPI |
| `src/RobloxManager.Data` | SQLite (Microsoft.Data.Sqlite), migraciones y repositorios |
| `src/RobloxManager.App` | Interfaz WPF con MVVM (CommunityToolkit.Mvvm) y tema oscuro |
| `tests/RobloxManager.Tests` | 160 pruebas automatizadas (xUnit) |
| `tests/RobloxManager.TestHost` | Proceso auxiliar inofensivo sobre el que se prueban los límites |
| `installer/RobloxManagerUltimate.iss` | Script de Inno Setup 6 |
| `build.ps1` | Compila, prueba, publica y empaqueta |
| `artifacts/` | Resultado: `RobloxManagerUltimate-Setup-1.5.0.exe`, ZIP portable y `publish/RobloxManagerUltimate.exe` |

## Cómo abrir la app

1. Haz doble clic en `artifacts\RobloxManagerUltimate-Setup-1.5.0.exe` y sigue el asistente (no pide administrador).
2. Ábrela desde el **menú Inicio**, buscando «Roblox Manager Ultimate», o desde el acceso directo del escritorio si lo marcaste.

Sin instalar: abre `artifacts\publish\RobloxManagerUltimate.exe`, o descomprime el ZIP portable en cualquier carpeta y ejecuta `RobloxManagerUltimate.exe`.

## Instalación

- **Instalador:** ejecuta `artifacts\RobloxManagerUltimate-Setup-1.5.0.exe`. Por defecto instala solo para tu usuario, sin pedir permisos de administrador.
- **Portable:** descomprime el ZIP y ejecuta `RobloxManagerUltimate.exe`.

Ninguna de las dos opciones necesita tener .NET instalado (la aplicación es autocontenida).

Los datos se guardan en `%LOCALAPPDATA%\RobloxManagerUltimate\`: `data.db`, `logs\` y `avatars\`. Al desinstalar no se borran.

## Compilar desde el código

Requisitos: el SDK de .NET 10 (`winget install Microsoft.DotNet.SDK.10`) y, si quieres generar el instalador, Inno Setup 6 (`winget install JRSoftware.InnoSetup`).

```powershell
.\build.ps1                 # compila, ejecuta las pruebas, publica, crea el ZIP y el instalador
.\build.ps1 -SkipTests      # sin pruebas
dotnet test tests\RobloxManager.Tests
```

## Funciones y cómo funcionan

### Detección de instancias
- Cada segundo (intervalo configurable) se hace un *snapshot* Toolhelp32 y se buscan los procesos `RobloxPlayerBeta.exe`.
- Cada instancia se identifica por **PID + hora de creación + ruta del ejecutable**. La aplicación mantiene abierto un handle `SYNCHRONIZE` por instancia, lo que impide confundir un PID reutilizado.
- Antes de cualquier acción (aplicar límites, cerrar) se vuelve a comprobar esa identidad.
- De cada instancia se muestra: Working Set, Private Bytes, CPU, hilos, handles, ventana (título, estado *No responde*) y si pertenece a un Job.

### Límite de RAM
| Opción | Cómo | Qué pasa al llegar al tope |
|---|---|---|
| **RAM máxima por instancia** (recomendada) | `SetProcessWorkingSetSizeEx` + `QUOTA_LIMITS_HARDWS_MAX_ENABLE`, la misma técnica que RobloxMultiHub. No requiere administrador | **Roblox sigue funcionando.** Lo que no cabe pasa a memoria en espera o al archivo de paginación. Es la cifra del Administrador de tareas |
| Modo ligero en segundo plano | Prioridad Idle + modo eficiencia de Windows (EcoQoS) + `EmptyWorkingSet` cada 20 s cuando la ventana no tiene el foco | Al enfocar la ventana vuelve a prioridad normal |
| Memoria comprometida (avanzado) | `JOB_OBJECT_LIMIT_PROCESS_MEMORY` | **Las reservas de memoria fallan y Roblox puede cerrarse.** Roblox reserva unos 3–5 GB |
| Memoria agregada del Job (avanzado) | `JOB_OBJECT_LIMIT_JOB_MEMORY` | Igual que la anterior, sumando los procesos del Job |

- **RAM en uso (Working Set)** es la RAM física que ocupa ahora. **Comprometida (Private Bytes)** es toda la memoria reservada, mucho mayor. Antes de la versión 1.2, el «límite de RAM» de la app limitaba la comprometida: con 750 MB podía cerrar Roblox y no bajaba la cifra del Administrador de tareas. La migración 5 pasa esos valores al tope correcto.
- Tras aplicar un límite, el valor se **lee de vuelta desde Windows** y se muestra como verificado.

### Calcular configuración mínima (Resource Manager → botón, o «Optimizar» en cada instancia)
1. Vacía la RAM de la instancia y mide durante 20 s cuánta vuelve a usar (su conjunto activo), además de la CPU media y el pico.
2. Aplica como tope el conjunto activo + 10 % + 50 MB y vigila 25 s: fallos de página de la instancia, lecturas de disco del sistema (`\Memory\Pages Input/sec`) y si la ventana deja de responder.
3. Si la instancia sufre, sube 150 MB y repite (hasta 4 intentos).
4. Al terminar restaura el estado anterior y muestra la RAM mínima estable, el tope de CPU recomendado (1,5 × pico medido) y cuántas instancias caben en tu PC. Puedes **aplicarlo a esa instancia** o **guardarlo como perfil «Óptimo (calculado)» y aplicarlo a todas**.

Es la idea del «cap probe» de RobloxMultiHub (bajar el tope mientras se vigilan los fallos de página), pero por instancia y en 1–2 minutos en vez de 3 minutos por cada paso de 50 MB.

### Límite de CPU
- Usa `JobObjectCpuRateControlInformation` con `ENABLE | HARD_CAP`. Windows recibe `CpuRate = % × 100` sobre 10.000 ciclos de **todos** los procesadores lógicos.
- Ejemplo: un 30 % en un equipo de 28 procesadores lógicos equivale a unos 8,4 procesadores a plena carga.
- **La afinidad** (`SetProcessAffinityMask`) elige *en qué* procesadores lógicos se ejecuta el proceso; no limita *cuánto* los usa. Al quitarla se restaura la máscara original. Solo cubre el grupo de procesadores 0 (64 procesadores como máximo).
- Windows no permite sacar un proceso de un Job. Por eso «Quitar límites» deja el Job sin ninguna restricción.
- Por defecto, los límites se quitan al cerrar la aplicación (opción en Settings). Si se mantienen, siguen activos mientras Roblox esté abierto. Tras reiniciar la aplicación ya no se pueden relajar, porque un Job anidado solo puede añadir restricciones.

### GPU y VRAM (solo monitorización)
- Uso por proceso y por motor de GPU con `\GPU Engine(*)\Utilization Percentage`, calculado igual que el Administrador de tareas.
- VRAM dedicada y compartida por proceso con `\GPU Process Memory(*)`, y totales por adaptador con `\GPU Adapter Memory(*)`.
- Nombre del adaptador y VRAM total mediante DXGI.
- **NVIDIA:** adaptador opcional NVML (`nvml.dll`, incluido en el controlador) que añade temperatura y consumo. Para AMD se puede añadir otro adaptador implementando `IGpuVendorProvider`.
- Windows no permite limitar la GPU por proceso, así que la aplicación no muestra límites de GPU. Los datos que no se pueden obtener aparecen como **N/D**.

### FPS
- Usa una sesión ETW en tiempo real, como PresentMon, que lee los eventos `Present` de DXGI (ID 42/55) y D3D9 (ID 1). **No se inyecta nada en Roblox.**
- Muestra FPS actuales, media, mínimo, máximo, 1 % low, tiempo de frame y una gráfica de los últimos 60 s. Los valores llegan con unos 2 s de retraso por el búfer de ETW.
- **Requiere administrador.** Sin permisos, la aplicación lo indica y ofrece «Reiniciar como administrador».
- No cubre Vulkan ni OpenGL. Si no hay datos fiables, muestra N/D.

### Cuentas
- **Añadir cuenta:** se abre una ventana con la página oficial `roblox.com/login`, dentro de un perfil de navegador WebView2 temporal y aislado. Tú escribes el usuario, la contraseña y el captcha; la app no lee la página ni la contraseña. Cuando Roblox crea la sesión (cookie `.ROBLOSECURITY`), la app la comprueba con `users.roblox.com/v1/users/authenticated`, la guarda **cifrada con DPAPI** y borra el perfil temporal.
- **Jugar:** pide un ticket a `auth.roblox.com/v1/authentication-ticket` (con el token CSRF que exige Roblox) y abre el cliente instalado con `roblox-player:` y ese ticket. Es el mismo flujo que usa la web al pulsar «Jugar».
- **Destino:** acepta un Place ID, un enlace `roblox.com/games/…`, un enlace de servidor privado (`privateServerLinkCode`) y, opcionalmente, el JobId de un servidor concreto. Si se deja vacío, abre Roblox en la pantalla de inicio con esa cuenta.
- **Sesión renovada:** si Roblox rota la cookie, se guarda la nueva. Si la sesión caduca o Roblox la cierra, la cuenta aparece como «Sesión caducada» y basta con «Iniciar sesión» otra vez.
- **Varias cuentas:** marca varias y pulsa «Jugar con las marcadas». Se lanzan una tras otra, con una pausa configurable. Las marcadas que **ya están jugando** (con su ventana de Roblox abierta) se saltan, porque abrirlas otra vez haría que Roblox expulsara la partida que ya tienen; así, tras una caída, puedes marcar todas y solo se abren las que faltan. «Jugar» en una cuenta que ya está jugando pide confirmación.
- **Cada cuenta puede tener un perfil de RAM/CPU:** la instancia que se abre al pulsar «Jugar» se asocia sola a la cuenta y recibe sus límites.
- Avatar, nombre y display name se obtienen de las API públicas de Roblox. El alias y las notas son locales, y las notas también van cifradas.
- **Seguridad:** la sesión equivale a tener la cuenta abierta. Solo se envía a `*.roblox.com` por HTTPS, nunca se escribe en los registros ni se muestra en pantalla, y solo se descifra en el momento de lanzar. «Olvidar sesión» o «Eliminar» la borran del disco. Nunca se importan cookies de otros navegadores.

### Varias instancias a la vez
- Con la opción activada (Settings), la app crea y retiene el mutex `ROBLOX_singletonMutex` **antes** de que arranque Roblox. Así cada cliente nuevo cree que es el primero. Es la técnica de los gestores de cuentas habituales; no inyecta nada en Roblox.
- **Requisito:** Roblox debe estar cerrado del todo, incluido el icono de la bandeja, cuando la app toma el mutex. Si Roblox ya estaba abierto, la app lo indica. En Settings, «Activar ahora» te pide confirmación, cierra todos los procesos de Roblox (también el de la bandeja; si estabas jugando, sales de la partida) y toma el mutex en cuanto Windows lo libera. Solo cierra ejecutables de Roblox verificados.
- Roblox no soporta oficialmente varias instancias, y una actualización del cliente puede cambiar el nombre del mutex y romper esta función.

### App Account (tu configuración en cualquier PC)
- **Crear perfil:** nombre + contraseña. Tus ajustes y perfiles de RAM/CPU se guardan cifrados en un archivo `.rmuprofile` dentro de tu carpeta en la nube (por defecto `OneDrive\RobloxManagerUltimate`). También puedes usar Google Drive, Dropbox o un USB.
- **Sincronización automática:** cada cambio en Settings o Profiles se guarda a los ~3 s. Al arrancar, si otro PC guardó algo más nuevo, se aplica aquí.
- **Reinstalar u otro PC:** abre App Account → «Iniciar sesión» → tu contraseña, y se restaura todo. Los perfiles se emparejan por nombre, así que tus cuentas conservan el perfil asignado.
- **Nunca viajan:** las cuentas de Roblox, sus sesiones y las notas se quedan solo en ese PC.
- **Cifrado:** AES-256-GCM con una clave derivada de la contraseña (PBKDF2-SHA256, 600 000 iteraciones). El nombre del perfil va autenticado. La contraseña no se guarda; solo la clave derivada, protegida con DPAPI. **Si olvidas la contraseña no se puede recuperar.**
- **Sin servidores:** cada usuario guarda su archivo en su propia nube. Quien publique la app no tiene que mantener ni pagar ningún servidor, ni custodia datos de nadie.
- **Exportar / Importar copia:** archivo cifrado con contraseña para quien no use nube, o como respaldo.

### Unirse al servidor de otra cuenta
- **«Unirse al servidor de…»** (Cuentas): elige una instancia abierta, por ejemplo tu Main. Se rellenan su place y su JobId, sacados de «! Joining game '<JobId>' place <id>», para que las cuentas marcadas entren al mismo servidor.
- Lee el **registro del propio cliente de Roblox** (`%LOCALAPPDATA%\Roblox\logs`), solo lectura y por bloques. El registro se asocia a cada instancia por su hora de inicio.
- La auto-reconexión que había hasta la 1.4.9 se quitó en la 1.5.0 porque no volvía a entrar de forma fiable. En su lugar están los avisos de desconexión (con «Volver a entrar» a un clic) y, para que Roblox no te expulse por inactividad, el antikick.

### Avisos de desconexión
- **Ajustes → Avisos de desconexión** (activado por defecto): avisa cuando una cuenta **se desconecta de la partida**, **no responde durante más de 2 minutos** o **Roblox se cierra solo** mientras tenía la ventana del juego abierta. Solo vigila instancias asociadas a una cuenta.
- La desconexión se lee del **registro del propio cliente de Roblox** (solo lectura): «Disconnection Notification» o «Client has been disconnected» **sin un nuevo «Joining game» en 45 s**. Los cambios de servidor (teletransportes) registran el mismo aviso pero vuelven a entrar en ~1 s, así que no cuentan. Si cierras tú la ventana (X / Alt+F4, «Type 35» en el registro), la cierras desde la app o se cierra un Roblox que solo estaba en la bandeja, no hay aviso.
- Cada problema se avisa **una vez**: sale un mensaje en la app, parpadea su botón en la barra de tareas (si no está delante) y suena un aviso (opcional; como mucho uno cada 5 s aunque caigan varias cuentas a la vez).
- **Webhook de Discord (opcional):** pega la URL de un webhook de un canal tuyo (canal → Integraciones → Webhooks) y cada aviso llega también a Discord, incluido el móvil. Solo se aceptan direcciones `https://discord.com/api/webhooks/…` (y discordapp/ptb/canary), los mensajes no mencionan a nadie (`allowed_mentions` vacío) y la URL nunca se escribe en los registros. «Enviar prueba» comprueba que funciona.
- **Últimos avisos** (en la misma tarjeta): los 15 últimos, con un botón **Volver a entrar** que cierra normalmente lo que quede de esa instancia y abre la cuenta en el mismo juego. La app nunca lo hace sola.

### Orden de las cuentas
- En **Cuentas**, cada cuenta muestra su posición (1, 2, 3…) y dos flechas para subirla o bajarla. El orden se guarda en la base de datos (migración 9).
- El **antikick** y **«Organizar ventanas»** siguen este orden. Las cuentas nuevas se añaden al final.
- **Ordenar por nombre** (pide confirmación) las ordena por su nombre visible en orden natural: «Alt Farm 2» va antes que «Alt Farm 10». Al actualizar desde la 1.4.x las cuentas se numeran así la primera vez.

### Elegir el monitor
- **Cuentas → Abrir en** (o Ajustes → Ventanas e inicio): lista de los monitores conectados con su número, resolución, Hz y modelo, por ejemplo «Monitor 2 · 1920×1080 · 144 Hz · VG259». **Identificar** muestra el número de cada uno en su pantalla durante 3 segundos.
- Con un monitor elegido, cada ventana de Roblox **nueva** se mueve allí al aparecer, conservando su tamaño si cabe (una maximizada sigue maximizada y una a pantalla completa sigue a pantalla completa). Se comprueba otra vez a los 3 s, porque Roblox puede devolver su ventana al último sitio mientras carga. Después puedes arrastrarla a donde quieras. Las que ya estaban abiertas no se mueven.
- Se puede cambiar entre una cuenta y otra para repartirlas. **Organizar ventanas** junta todas las de Roblox en el monitor elegido.
- **Automático** (por defecto): Roblox decide dónde abre, y «Organizar ventanas» usa el monitor donde está la app.
- El monitor se recuerda por su identificador físico, no por su número. Si está desconectado se actúa como en automático y se vuelve a usar al conectarlo. Es propio de cada PC: no se sincroniza con el App Account.
- Tiene en cuenta que cada monitor puede tener otra escala de Windows (100 %, 150 %…): tras mover la ventana se comprueba su tamaño y se corrige.

### Ventanas de Roblox
- **Organizar ventanas** (Instancias y Ajustes → Ventanas e inicio): coloca todas las ventanas de Roblox en cuadrícula en el monitor elegido (en automático, en el que está la app), en el orden de la página Cuentas. Elige el número de columnas que deja la imagen 16:9 más grande (12 ventanas en 1920×1080 → 4×3). Restaura las ventanas minimizadas o maximizadas, compensa el borde invisible de Windows 10/11 para que se toquen sin huecos y no quita el foco a la ventana que estás usando. Usa `SetWindowPos`, lo mismo que arrastrar una ventana.
- **Nombre de la cuenta en cada ventana** (Ajustes, desactivado por defecto): cada ventana pasa a llamarse «Roblox · cuenta» en la barra de tareas y en Alt+Tab (`WM_SETTEXT`). Al desactivarlo o cerrar la app vuelven a llamarse «Roblox».
- **Organizar solas las ventanas nuevas** (Ajustes → Ventanas e inicio, desactivado por defecto): cuando aparece una ventana de Roblox nueva, a los 5 s se organizan todas. Cada ventana nueva reinicia la cuenta atrás, así que al abrir 12 cuentas seguidas se organizan una sola vez al final. Las ventanas que ya estaban abiertas al iniciar la app no cuentan como nuevas.
- **Cerrar todas** (Instancias): pide confirmación y cierra cada ventana como si pulsaras la X.

### Atajos de teclado globales
- Funcionan desde cualquier ventana, también con Roblox delante: **Ctrl+Alt+A** activa o desactiva el antikick (con aviso), **Ctrl+Alt+O** organiza las ventanas y **Ctrl+Alt+R** abre Roblox Manager (también desde la bandeja). También aparecen en el menú del icono de la bandeja.
- Usan `RegisterHotKey`, la función de Windows para atajos globales; no leen el resto del teclado. Si otro programa ya usa uno, ese atajo se salta y Ajustes → Ventanas e inicio lo indica. Se pueden desactivar en el mismo sitio.

### Icono en la bandeja del sistema
- Mientras la app está abierta tiene un icono junto al reloj. Clic: abre la ventana. Clic derecho: **Abrir Roblox Manager**, **Antikick** (activar/desactivar), **Organizar ventanas** y **Salir**. Al pasar el ratón muestra cuántas ventanas de Roblox hay y si el antikick está activo.
- **Ajustes → Ventanas e inicio → Al cerrar o minimizar, seguir en la bandeja del sistema** (desactivado por defecto): la X y el botón de minimizar ocultan la ventana en lugar de cerrar la app, así el antikick y los avisos siguen funcionando aunque cierres la ventana sin querer. Para cerrarla del todo: clic derecho en el icono → Salir. Al actualizar, reiniciar o cerrar sesión en Windows la app se cierra normalmente.
- Si además está activado «Abrir con Windows», la app arranca directamente en la bandeja.
- Los **avisos de desconexión** también salen como notificación de Windows cuando la ventana no está delante (oculta, minimizada o detrás de otra).
- Si abres la app cuando ya está abierta (aunque esté oculta en la bandeja), se trae al frente la ventana que ya estaba.

### Abrir con Windows
- **Ajustes → Ventanas e inicio → Abrir la app al iniciar Windows**: crea el valor `RobloxManagerUltimate` en `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` (solo tu usuario, sin administrador; aparece en «Aplicaciones de inicio» de Windows). La app se abre minimizada en la barra de tareas, con el antikick y las varias cuentas como los dejaste.
- No se sincroniza con el App Account (es de cada PC). El desinstalador borra ese valor.
- Si mueves la app (copia portable), al abrirla desde el sitio nuevo se actualiza la ruta, pero solo cuando el programa registrado ya no existe: abrir una vez otra copia no le quita el sitio a la que elegiste.

### Playtime (horas jugadas)
- Cuenta el tiempo de cada cuenta **mientras su instancia está dentro de un juego** (con ventana) y la app está abierta. Las instancias que solo están en la bandeja no cuentan, y cada cuenta se cuenta una vez aunque tenga varias instancias.
- **Las horas son permanentes:** solo se acumulan. Ni «Borrar historial» ni eliminar una cuenta del gestor las borra; la base de datos rechaza cualquier borrado o reducción (triggers de la migración v8). Una cuenta eliminada sigue en la clasificación como «Cuenta eliminada», y si vuelves a añadir el mismo usuario de Roblox recupera sus horas.
- Se guarda por cuenta y día (tabla `Playtime`). Al instalar la 1.4.0 se calcularon las horas anteriores a partir del historial de rendimiento ya guardado.
- Muestra el total de todas las cuentas, las últimas 2 semanas, las horas por día y la clasificación por cuenta.
- **Compartir instantánea:** genera una imagen PNG (total, últimas 2 semanas y cada cuenta con avatar y barra), la **copia al portapapeles** para pegarla en Discord o WhatsApp con Ctrl+V y la guarda en `Imágenes\Roblox Manager Ultimate`. La opción «Ocultar nombres de usuario» deja solo alias y nombres visibles.

### Discord Rich Presence
- Muestra «Jugando a **Roblox Manager Ultimate**» con su logo en el perfil de Discord: cuántas cuentas gestionas, cuántas instancias están jugando, las horas totales y el tiempo desde que abriste la app. Se puede desactivar o ocultar las cifras en Settings → Discord.
- Usa el IPC local de Discord (`\.\pipe\discord-ipc-N`) implementado sin librerías externas. Se reconecta solo cuando se abre o cierra Discord.
- **Configuración (una vez, quien publica la app):**
  1. https://discord.com/developers/applications → **New Application** → nombre «Roblox Manager Ultimate» (es lo que se lee tras «Jugando a»).
  2. En **General Information** sube `discord\logo.png` como icono y copia el **Application ID**.
  3. En **Rich Presence → Art Assets** sube `discord\logo.png` con el nombre de recurso **`logo`**, y `discord\badge.png` con el nombre **`badge`** (la insignia pequeña que acompaña a la etiqueta personal de Settings → Discord).
  4. Pon el Application ID en `DiscordPresenceService.BuiltInApplicationId` (ya configurado: `1578488702781493480`) (el botón «Descargar la app» apunta a `DownloadUrl`, la última Release de GitHub; Discord no te muestra el botón a ti mismo, solo a los demás) y recompila. Cada usuario también puede poner un ID propio en Settings → Discord.
- El Application ID no es secreto: Discord solo lo usa para mostrar el nombre y el logo.

### Abrir y cerrar instancias
- **Abrir:** usa el deep link documentado `roblox://placeId=<id>` ([docs](https://create.roblox.com/docs/production/promotion/deeplinking)); Roblox lo marca como obsoleto en favor de los *share links*. Sin Place ID, abre roblox.com.
- **Cerrar:** envía `WM_SYSCOMMAND/SC_CLOSE`, igual que pulsar la X (Roblox ignora un `WM_CLOSE` simple, comprobado). El cliente actual se queda residente en la bandeja del sistema; esas instancias aparecen como «En segundo plano (bandeja)». «Forzar cierre» pide confirmación y solo funciona sobre una instancia verificada de un ejecutable gestionado.

### Perfiles
Hay cuatro perfiles predefinidos (Low Resources, Balanced, Performance y Custom) que se pueden editar y duplicar. También puedes crear, eliminar y asignar perfiles a una instancia o a todas. Si marcas un perfil como predeterminado, puede aplicarse automáticamente a cada instancia nueva. Todo se guarda en SQLite.

### Idioma (español / English)
Toda la interfaz está en español e inglés. El instalador pregunta el idioma y lo guarda; después se cambia en **Ajustes → Idioma · Language** (Settings en inglés). La elección se guarda en `HKCU\Software\RobloxManagerUltimate\Language` (`es` o `en`) y se usa cada vez que abres la app; al cambiarla, la app ofrece reiniciarse para aplicarla. Si no hay nada guardado, usa español cuando Windows está en español e inglés en cualquier otro caso. Las fechas y los números siguen el formato del idioma elegido. Una prueba automática comprueba que todos los textos de la interfaz tienen traducción. Los nombres de las páginas y de los perfiles predefinidos también se muestran en español (Panel, Cuentas, Instancias, Horas jugadas, Gestor de recursos, Perfiles, Ajustes, Cuenta de la app; Bajo consumo, Equilibrado, Rendimiento, Personalizado); en la base de datos los perfiles conservan su nombre original.

### Antikick (anti-AFK)
- Un solo interruptor en la barra lateral activa el antikick para todas las cuentas abiertas; se queda guardado al cerrar la app.
- Cada 2 minutos (configurable en **Ajustes → Antikick**: de 1 a 15 minutos) hace una ronda: pone delante cada ventana de Roblox **en el orden de la página Cuentas** (las cuentas de una misma persona por hora de inicio y las ventanas sin cuenta al final), le da **un clic derecho en el centro** (gira la cámara un instante), **la tecla Espacio** (salta) o **varios clics izquierdos en el centro** (de 1 a 10 por ventana, 3 por defecto; si en el centro hay un botón del juego, lo pulsa), y vuelve a dejar la ventana activa, el ratón y las ventanas minimizadas como estaban.
- Usa `SendInput`, el mismo camino que un ratón o teclado físico; Roblox solo cuenta la entrada que llega a su ventana cuando está delante. No inyecta nada en Roblox.
- Si estás escribiendo o moviendo el ratón, espera a que pares un momento (hasta 45 s) antes de tocar cada ventana, para no robarte pulsaciones. Nunca envía el clic si no consigue poner delante la ventana correcta.
- No conviene usar a la vez otro autoclicker (por ejemplo TinyTask) sobre las mismas ventanas.

### Actualizaciones desde la app
- Al abrir la app (y cada 6 horas mientras está abierta) se consulta la última *Release* publicada en GitHub (`api.github.com/repos/Manekkos/Roblox-Manager-Ultimate/releases/latest`). Los borradores y las *pre-release* nunca se ofrecen.
- Si hay una versión más nueva, aparece «Nueva actualización disponible» con el número de la versión nueva y la tuya: **Actualizar** o **Ahora no**. En la barra lateral queda un aviso «Nueva versión X».
- **Actualizar** muestra las novedades de esa versión (el texto de la Release; si está escrito con un apartado «Español» y otro «English», solo se muestra el del idioma de la app) con **Aceptar y actualizar** o **Rechazar**.
- **Aceptar** descarga el instalador solo desde las descargas de este repositorio, comprueba el tamaño y el SHA-256 que publica GitHub, lo ejecuta en modo silencioso (mismo tipo de instalación y mismo idioma) y cierra la app; el instalador la vuelve a abrir ya actualizada. Cuentas, ajustes y horas se conservan.
- **Rechazar** hace que esa versión no se vuelva a ofrecer al abrir la app; se puede instalar cuando quieras desde **Ajustes → Actualizaciones**, donde también puedes buscar actualizaciones a mano o desactivar el aviso.
- La copia portable (ZIP) no se actualiza sola: «Abrir la descarga» abre la Release para bajar el ZIP nuevo.
- **Para publicar una versión:** sube `RobloxManagerUltimate-Setup-<versión>.exe` a una Release con la etiqueta `v<versión>` (por ejemplo `v1.5.0`). El instalador tiene que llamarse así para que la app lo reconozca.

### Base de datos
**Copias de seguridad automáticas:** al abrir la app y cada hora mientras está abierta se comprueba si ya hay copia de hoy; si no, se hace una en `backups\data-AAAA-MM-DD.db` con la copia en caliente de SQLite (coherente aunque la app esté escribiendo) y se conservan las 7 más recientes. En Ajustes → Sistema y datos: fecha de la última copia, «Hacer copia ahora» y «Abrir copias». Para recuperar una: cierra la app del todo, copia el archivo a la carpeta de datos y renómbralo a `data.db`. Las copias contienen las mismas sesiones cifradas con DPAPI que `data.db`.

Tablas: `Accounts`, `Instances`, `Profiles`, `ResourceLimits` (historial de cambios), `Settings` y `PerformanceHistory`. La versión del esquema se controla con `PRAGMA user_version` y migraciones ordenadas. Si se encuentra una base de datos incompatible, se renombra a `data.backup-<fecha>.db` (nunca se borra) y se crea una nueva.

## Seguridad y estabilidad
- `ProcessGuard` rechaza los PID 0 y 4, los procesos críticos (csrss, lsass, svchost, explorer…), cualquier ejecutable dentro de `%WINDIR%` y la propia aplicación.
- La aplicación se ejecuta como `asInvoker` y solo pide elevación (UAC) para medir FPS.
- Todos los handles nativos se gestionan con `SafeHandle`, y las pruebas comprueban que no hay fugas.
- La monitorización se hace en un hilo de fondo y las actualizaciones de la interfaz se agrupan para no bloquearla.
- Se registran las excepciones no controladas, y al salir (incluso tras un error fatal) se liberan Jobs, PDH y la sesión ETW.
- Los registros diarios están en `logs\` y no contienen secretos.

## Pruebas (160, verificadas el 19/12/2026)
- **Detección:** identidad estable, altas y bajas, procesos protegidos y PID reutilizados.
- **RAM en uso (estilo RobloxMultiHub):** el tope mantiene la RAM bajo el límite sin administrador mientras el proceso sigue reservando memoria; el modo ligero cambia la prioridad según el foco; el optimizador encuentra el mínimo de un «juego» que usa 300 MB y deja el proceso como estaba; la migración 5 corrige límites peligrosos.
- **RAM:** el límite estricto bloquea las asignaciones de verdad, se puede modificar y quitar, el límite del Job funciona, se pide confirmación por debajo del uso actual, «solo avisar» no impone nada y el Working Set se reporta como no estricto.
- **CPU:** el HARD_CAP reduce el tiempo de CPU medido; afinidad aplicada y restaurada.
- **Recuperación de errores:** procesos que ya terminaron, identidad falsificada, procesos críticos, validaciones y cierre seguro.
- **Persistencia:** migraciones, perfiles, ajustes corruptos, notas cifradas y recuperación de una base de datos incompatible.
- **Estadísticas:** sistema, GPU, cálculo de FPS y servicio de monitorización.
- **Recursos nativos:** 2000 Jobs, 300 escaneos y 100 lecturas de GPU sin fugas de handles.
- **Gestor de cuentas:** ticket con CSRF y rotación de sesión (servidor simulado), sesión caducada, URI de lanzamiento, intérprete de enlaces, sesión cifrada en reposo y guard de multi-instancia, y que «Activar ahora» encuentra y cierra el proceso que retiene el mutex (sobre el TestHost) y después lo toma.
- **App Account y registros:** cifrado (contraseña correcta, incorrecta, datos o nombre manipulados), traspaso de ajustes y perfiles a una instalación vacía sin cuentas de Roblox, sustitución conservando los ids, detección de desconexiones frente a teletransportes, lectura incremental con líneas a medias y asociación de registros por hora de inicio. Además se comprobó de punta a punta (crear, reinstalar, iniciar sesión, sincronizar entre dos PC, cerrar sesión) y sobre los registros reales.
- **Playtime y Discord:** acumulación por cuenta y día con ventana de 2 semanas, cálculo a partir del historial (migración 7), formato de trama del IPC de Discord y JSON de la actividad (límites, solo botones https). También se probó contra el Discord real: reconoce la tubería y el saludo, y rechaza un ID ficticio.
- **Idioma:** todos los textos de la interfaz tienen traducción al inglés con los mismos marcadores, no sobra ninguna traducción y el cambio de idioma cambia textos y formato de números. Los nombres en inglés de páginas y perfiles se muestran en español y los perfiles se guardan con su nombre original.
- **Antikick:** orden de las ventanas según la página Cuentas (varias ventanas por cuenta, cuentas borradas y ventanas sin cuenta), frecuencia limitada por debajo de los 20 minutos de Roblox, número de clics izquierdos entre 1 y 10 y valores por defecto. Además se comprobó con dos ventanas reales (una minimizada): cada una recibió su clic derecho, su Espacio o sus 4 clics izquierdos exactos, la minimizada volvió a minimizarse y la ventana activa y el ratón quedaron como estaban. No se ha probado todavía con Roblox abierto.
- **Bandeja del sistema (app real, con una carpeta de datos de prueba):** sin la opción, la X cierra la app; con la opción, la X y minimizar ocultan la ventana y la app sigue en marcha; al abrir la app otra vez, la ventana oculta vuelve al frente y la segunda copia se cierra sola.
- **Elegir el monitor (app real, con ventanas de prueba en un monitor 4K al 150 % y otro Full HD al 100 %):** las ventanas nuevas (normal, maximizada, a pantalla completa y una que vuelve sola a su sitio a los 2,5 s) acaban en el monitor elegido con el tamaño correcto; una abierta antes que la app no se mueve; «Organizar solas» las coloca en cuadrícula exacta en ese monitor; con el monitor desconectado se quedan donde se abren. No se ha probado todavía con ventanas reales de Roblox.
- **Copias de seguridad:** una copia por día con los datos completos (se comprueba abriéndola), nunca se queda un archivo a medias, se conservan las 7 más nuevas sin tocar otros archivos de la carpeta, y «Hacer copia ahora» sustituye la de ese día.
- **Atajos, ventanas nuevas y saltar cuentas que ya juegan (app real, con datos de prueba):** los atajos se registran (en este PC Ctrl+Alt+M estaba ocupado por otro programa, por eso se usa Ctrl+Alt+R), el de abrir trae la ventana desde la bandeja y el del antikick lo cambia; la copia diaria se crea al abrir la app. No se ha probado todavía «Organizar solas» ni el salto de cuentas con ventanas reales de Roblox.
- **Avisos de desconexión:** con líneas reales del registro de Roblox, un cambio de servidor no avisa, una desconexión real avisa una sola vez y solo pasados los 45 s, y una nueva caída tras volver a entrar avisa otra vez; una ventana congelada avisa a los 2 minutos, una vez por congelación; un cierre solo avisa si tenía ventana de juego, no lo pidió el usuario (Type 35) ni la app, y no era un Roblox de la bandeja. Webhook: solo direcciones oficiales de Discord (se rechazan http, otros dominios, otros puertos y rutas), mensaje JSON de máximo 2000 caracteres sin menciones, y los errores no incluyen la URL (contra un servidor simulado). No se ha probado todavía con una desconexión real de Roblox ni con un webhook real.
- **Orden y ventanas:** las cuentas nuevas van al final, el orden guardado se mantiene al editar una cuenta, la migración 9 numera las cuentas existentes por nombre en orden natural (Alt 1, 2, 10) y apaga la antigua auto-reconexión, un orden manual no se vuelve a tocar y «Ordenar por nombre» lo restablece; la cuadrícula elige 4×3 para 12 ventanas en Full HD, cubre la pantalla sin huecos ni solapes y respeta monitores que no empiezan en 0,0. Además se comprobó con 4 ventanas reales (una minimizada y otra maximizada): quedaron exactamente en su celda, sin cambiar la ventana activa, y el título cambió a «Roblox · Main» y volvió a «Roblox». No se ha probado todavía con ventanas de Roblox.
- **Actualizaciones:** lectura de etiquetas de versión, solo se aceptan Releases publicadas con un instalador de este repositorio (se rechazan borradores, pre-release, otros dominios u otros repositorios), notas separadas por idioma, argumentos del instalador según el tipo de instalación y descarga verificada (tamaño, SHA-256 y que sea un ejecutable) contra un servidor simulado. Además se probó de punta a punta contra GitHub: una copia marcada como 1.4.6 encontró la 1.4.7 publicada, mostró las preguntas y las novedades, descargó el instalador (SHA-256 verificado), cerró la app e instaló la 1.4.7.

Los límites destructivos solo se prueban sobre `RobloxManager.TestHost.exe`, nunca sobre procesos de terceros ni del sistema.

### Qué no está verificado automáticamente
- **Login y lanzamiento con una cuenta real:** la ventana de login carga la página oficial (comprobado), pero el inicio de sesión y el ticket con una sesión real no se han probado, porque requieren que inicies sesión tú. El flujo del ticket sí está probado contra un servidor simulado.
- **Varias instancias a la vez:** no se ha probado de principio a fin. Durante la prueba había un Roblox en la bandeja que ya tenía el mutex, y la app lo detectó correctamente como «bloqueada».
- **FPS con ETW:** necesita administrador, así que no se ha probado de principio a fin. Sí está probado el cálculo con datos sintéticos y que el estado «requiere administrador» se muestra bien.
- **Límites sobre un cliente real de Roblox:** solo se ha comprobado el límite de CPU (03/12/2026). Roblox ya viene dentro de un Job de su lanzador; aun así, el Job anidado se aceptó y el tope del 50 % se verificó con Windows. Roblox siguió en ejecución con el límite, al quitarlo, al liberar el Job y 30 s después. El límite estricto de RAM no se ha probado sobre Roblox, porque puede provocar que se cierre por falta de memoria.
- **Instalador:** se compila correctamente, pero no se ha ejecutado una instalación completa durante el desarrollo.

## Diagnóstico para desarrolladores
Si defines `RMU_DATA_DIR=<carpeta>`, la aplicación usa esa carpeta para la base de datos y los registros en lugar de `%LOCALAPPDATA%\RobloxManagerUltimate` (para probar sin tocar los datos reales). Esa copia funciona aparte de la normal (puede estar abierta a la vez) y nunca cambia la entrada de «Abrir con Windows».

Si defines `RMU_SNAPSHOT_DIR=<carpeta>`, la aplicación guarda una captura PNG de cada página, y de las páginas largas una por cada pantalla hacia abajo (útil para revisar la interfaz automáticamente).

## Publicar la app
- **Qué subir:** `artifacts\RobloxManagerUltimate-Setup-<versión>.exe` (instalador) y/o el ZIP portable, por ejemplo como *Release* de GitHub. Ninguno necesita .NET instalado.
- **SmartScreen:** sin firma de código, Windows mostrará «Windows protegió tu PC» la primera vez (los usuarios pulsan «Más información → Ejecutar de todas formas»). Para evitarlo hace falta un certificado de firma de código.
- **Avisos para los usuarios:** la app no está afiliada a Roblox. Roblox no soporta oficialmente varias instancias a la vez y puede cambiar el cliente en cualquier actualización. La sesión guardada de cada cuenta equivale a tener la cuenta abierta; está cifrada para el usuario de Windows de ese PC.
- **Datos de cada usuario:** viven en su PC (`%LOCALAPPDATA%\RobloxManagerUltimate`) y, si crea un App Account, en su propia nube. Ningún servidor tuyo recibe nada.
