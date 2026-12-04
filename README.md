# Roblox Manager Ultimate

Gestor de escritorio para Windows 10/11 (x64) que detecta las instancias de Roblox, aplica **lÃ­mites reales de RAM y CPU por instancia** con Windows Job Objects, monitoriza GPU/VRAM/FPS y funciona como **gestor de cuentas**: inicias sesiÃ³n una vez por cuenta (login oficial de roblox.com), la sesiÃ³n se guarda cifrada y puedes jugar con cualquier cuenta, o con varias a la vez, sin volver a iniciar sesiÃ³n.

> Proyecto independiente: no estÃ¡ afiliado a Roblox Corporation ni lo respalda. Â«RobloxÂ» es una marca de Roblox Corporation.

## Contenido

| Ruta | DescripciÃ³n |
|---|---|
| `RobloxManagerUltimate.sln` | SoluciÃ³n |
| `src/RobloxManager.Core` | Win32/Job Objects, detecciÃ³n de procesos, lÃ­mites, GPU (PDH + DXGI + NVML), FPS (ETW), API pÃºblica de Roblox, DPAPI |
| `src/RobloxManager.Data` | SQLite (Microsoft.Data.Sqlite), migraciones y repositorios |
| `src/RobloxManager.App` | Interfaz WPF con MVVM (CommunityToolkit.Mvvm) y tema oscuro |
| `tests/RobloxManager.Tests` | 80 pruebas automatizadas (xUnit) |
| `tests/RobloxManager.TestHost` | Proceso auxiliar inofensivo sobre el que se prueban los lÃ­mites |
| `installer/RobloxManagerUltimate.iss` | Script de Inno Setup 6 |
| `build.ps1` | Compila, prueba, publica y empaqueta |
| `artifacts/` | Resultado: `RobloxManagerUltimate-Setup-1.4.3.exe`, ZIP portable y `publish/RobloxManagerUltimate.exe` |

## CÃ³mo abrir la app

1. Haz doble clic en `artifacts\RobloxManagerUltimate-Setup-1.4.3.exe` y sigue el asistente (no pide administrador).
2. Ãbrela desde el **menÃº Inicio**, buscando Â«Roblox Manager UltimateÂ», o desde el acceso directo del escritorio si lo marcaste.

Sin instalar: abre `artifacts\publish\RobloxManagerUltimate.exe`, o descomprime el ZIP portable en cualquier carpeta y ejecuta `RobloxManagerUltimate.exe`.

## InstalaciÃ³n

- **Instalador:** ejecuta `artifacts\RobloxManagerUltimate-Setup-1.4.3.exe`. Por defecto instala solo para tu usuario, sin pedir permisos de administrador.
- **Portable:** descomprime el ZIP y ejecuta `RobloxManagerUltimate.exe`.

Ninguna de las dos opciones necesita tener .NET instalado (la aplicaciÃ³n es autocontenida).

Los datos se guardan en `%LOCALAPPDATA%\RobloxManagerUltimate\`: `data.db`, `logs\` y `avatars\`. Al desinstalar no se borran.

## Compilar desde el cÃ³digo

Requisitos: el SDK de .NET 10 (`winget install Microsoft.DotNet.SDK.10`) y, si quieres generar el instalador, Inno Setup 6 (`winget install JRSoftware.InnoSetup`).

```powershell
.\build.ps1                 # compila, ejecuta las pruebas, publica, crea el ZIP y el instalador
.\build.ps1 -SkipTests      # sin pruebas
dotnet test tests\RobloxManager.Tests
```

## Funciones y cÃ³mo funcionan

### DetecciÃ³n de instancias
- Cada segundo (intervalo configurable) se hace un *snapshot* Toolhelp32 y se buscan los procesos `RobloxPlayerBeta.exe`.
- Cada instancia se identifica por **PID + hora de creaciÃ³n + ruta del ejecutable**. La aplicaciÃ³n mantiene abierto un handle `SYNCHRONIZE` por instancia, lo que impide confundir un PID reutilizado.
- Antes de cualquier acciÃ³n (aplicar lÃ­mites, cerrar) se vuelve a comprobar esa identidad.
- De cada instancia se muestra: Working Set, Private Bytes, CPU, hilos, handles, ventana (tÃ­tulo, estado *No responde*) y si pertenece a un Job.

### LÃ­mite de RAM
| OpciÃ³n | CÃ³mo | QuÃ© pasa al llegar al tope |
|---|---|---|
| **RAM mÃ¡xima por instancia** (recomendada) | `SetProcessWorkingSetSizeEx` + `QUOTA_LIMITS_HARDWS_MAX_ENABLE`, la misma tÃ©cnica que RobloxMultiHub. No requiere administrador | **Roblox sigue funcionando.** Lo que no cabe pasa a memoria en espera o al archivo de paginaciÃ³n. Es la cifra del Administrador de tareas |
| Modo ligero en segundo plano | Prioridad Idle + modo eficiencia de Windows (EcoQoS) + `EmptyWorkingSet` cada 20 s cuando la ventana no tiene el foco | Al enfocar la ventana vuelve a prioridad normal |
| Memoria comprometida (avanzado) | `JOB_OBJECT_LIMIT_PROCESS_MEMORY` | **Las reservas de memoria fallan y Roblox puede cerrarse.** Roblox reserva unos 3â€“5 GB |
| Memoria agregada del Job (avanzado) | `JOB_OBJECT_LIMIT_JOB_MEMORY` | Igual que la anterior, sumando los procesos del Job |

- **RAM en uso (Working Set)** es la RAM fÃ­sica que ocupa ahora. **Comprometida (Private Bytes)** es toda la memoria reservada, mucho mayor. Antes de la versiÃ³n 1.2, el Â«lÃ­mite de RAMÂ» de la app limitaba la comprometida: con 750 MB podÃ­a cerrar Roblox y no bajaba la cifra del Administrador de tareas. La migraciÃ³n 5 pasa esos valores al tope correcto.
- Tras aplicar un lÃ­mite, el valor se **lee de vuelta desde Windows** y se muestra como verificado.

### Calcular configuraciÃ³n mÃ­nima (Resource Manager â†’ botÃ³n, o Â«OptimizarÂ» en cada instancia)
1. VacÃ­a la RAM de la instancia y mide durante 20 s cuÃ¡nta vuelve a usar (su conjunto activo), ademÃ¡s de la CPU media y el pico.
2. Aplica como tope el conjunto activo + 10 % + 50 MB y vigila 25 s: fallos de pÃ¡gina de la instancia, lecturas de disco del sistema (`\Memory\Pages Input/sec`) y si la ventana deja de responder.
3. Si la instancia sufre, sube 150 MB y repite (hasta 4 intentos).
4. Al terminar restaura el estado anterior y muestra la RAM mÃ­nima estable, el tope de CPU recomendado (1,5 Ã— pico medido) y cuÃ¡ntas instancias caben en tu PC. Puedes **aplicarlo a esa instancia** o **guardarlo como perfil Â«Ã“ptimo (calculado)Â» y aplicarlo a todas**.

Es la idea del Â«cap probeÂ» de RobloxMultiHub (bajar el tope mientras se vigilan los fallos de pÃ¡gina), pero por instancia y en 1â€“2 minutos en vez de 3 minutos por cada paso de 50 MB.

### LÃ­mite de CPU
- Usa `JobObjectCpuRateControlInformation` con `ENABLE | HARD_CAP`. Windows recibe `CpuRate = % Ã— 100` sobre 10.000 ciclos de **todos** los procesadores lÃ³gicos.
- Ejemplo: un 30 % en un equipo de 28 procesadores lÃ³gicos equivale a unos 8,4 procesadores a plena carga.
- **La afinidad** (`SetProcessAffinityMask`) elige *en quÃ©* procesadores lÃ³gicos se ejecuta el proceso; no limita *cuÃ¡nto* los usa. Al quitarla se restaura la mÃ¡scara original. Solo cubre el grupo de procesadores 0 (64 procesadores como mÃ¡ximo).
- Windows no permite sacar un proceso de un Job. Por eso Â«Quitar lÃ­mitesÂ» deja el Job sin ninguna restricciÃ³n.
- Por defecto, los lÃ­mites se quitan al cerrar la aplicaciÃ³n (opciÃ³n en Settings). Si se mantienen, siguen activos mientras Roblox estÃ© abierto. Tras reiniciar la aplicaciÃ³n ya no se pueden relajar, porque un Job anidado solo puede aÃ±adir restricciones.

### GPU y VRAM (solo monitorizaciÃ³n)
- Uso por proceso y por motor de GPU con `\GPU Engine(*)\Utilization Percentage`, calculado igual que el Administrador de tareas.
- VRAM dedicada y compartida por proceso con `\GPU Process Memory(*)`, y totales por adaptador con `\GPU Adapter Memory(*)`.
- Nombre del adaptador y VRAM total mediante DXGI.
- **NVIDIA:** adaptador opcional NVML (`nvml.dll`, incluido en el controlador) que aÃ±ade temperatura y consumo. Para AMD se puede aÃ±adir otro adaptador implementando `IGpuVendorProvider`.
- Windows no permite limitar la GPU por proceso, asÃ­ que la aplicaciÃ³n no muestra lÃ­mites de GPU. Los datos que no se pueden obtener aparecen como **N/D**.

### FPS
- Usa una sesiÃ³n ETW en tiempo real, como PresentMon, que lee los eventos `Present` de DXGI (ID 42/55) y D3D9 (ID 1). **No se inyecta nada en Roblox.**
- Muestra FPS actuales, media, mÃ­nimo, mÃ¡ximo, 1 % low, tiempo de frame y una grÃ¡fica de los Ãºltimos 60 s. Los valores llegan con unos 2 s de retraso por el bÃºfer de ETW.
- **Requiere administrador.** Sin permisos, la aplicaciÃ³n lo indica y ofrece Â«Reiniciar como administradorÂ».
- No cubre Vulkan ni OpenGL. Si no hay datos fiables, muestra N/D.

### Cuentas
- **AÃ±adir cuenta:** se abre una ventana con la pÃ¡gina oficial `roblox.com/login`, dentro de un perfil de navegador WebView2 temporal y aislado. TÃº escribes el usuario, la contraseÃ±a y el captcha; la app no lee la pÃ¡gina ni la contraseÃ±a. Cuando Roblox crea la sesiÃ³n (cookie `.ROBLOSECURITY`), la app la comprueba con `users.roblox.com/v1/users/authenticated`, la guarda **cifrada con DPAPI** y borra el perfil temporal.
- **Jugar:** pide un ticket a `auth.roblox.com/v1/authentication-ticket` (con el token CSRF que exige Roblox) y abre el cliente instalado con `roblox-player:` y ese ticket. Es el mismo flujo que usa la web al pulsar Â«JugarÂ».
- **Destino:** acepta un Place ID, un enlace `roblox.com/games/â€¦`, un enlace de servidor privado (`privateServerLinkCode`) y, opcionalmente, el JobId de un servidor concreto. Si se deja vacÃ­o, abre Roblox en la pantalla de inicio con esa cuenta.
- **SesiÃ³n renovada:** si Roblox rota la cookie, se guarda la nueva. Si la sesiÃ³n caduca o Roblox la cierra, la cuenta aparece como Â«SesiÃ³n caducadaÂ» y basta con Â«Iniciar sesiÃ³nÂ» otra vez.
- **Varias cuentas:** marca varias y pulsa Â«Jugar con las marcadasÂ». Se lanzan una tras otra, con una pausa configurable.
- **Cada cuenta puede tener un perfil de RAM/CPU:** la instancia que se abre al pulsar Â«JugarÂ» se asocia sola a la cuenta y recibe sus lÃ­mites.
- Avatar, nombre y display name se obtienen de las API pÃºblicas de Roblox. El alias y las notas son locales, y las notas tambiÃ©n van cifradas.
- **Seguridad:** la sesiÃ³n equivale a tener la cuenta abierta. Solo se envÃ­a a `*.roblox.com` por HTTPS, nunca se escribe en los registros ni se muestra en pantalla, y solo se descifra en el momento de lanzar. Â«Olvidar sesiÃ³nÂ» o Â«EliminarÂ» la borran del disco. Nunca se importan cookies de otros navegadores.

### Varias instancias a la vez
- Con la opciÃ³n activada (Settings), la app crea y retiene el mutex `ROBLOX_singletonMutex` **antes** de que arranque Roblox. AsÃ­ cada cliente nuevo cree que es el primero. Es la tÃ©cnica de los gestores de cuentas habituales; no inyecta nada ni toca procesos de Roblox.
- **Requisito:** Roblox debe estar cerrado del todo, incluido el icono de la bandeja, cuando la app toma el mutex. Si Roblox ya estaba abierto, la app lo indica y en Settings â†’ Â«Activar ahoraÂ» se reintenta.
- Roblox no soporta oficialmente varias instancias, y una actualizaciÃ³n del cliente puede cambiar el nombre del mutex y romper esta funciÃ³n.

### App Account (tu configuraciÃ³n en cualquier PC)
- **Crear perfil:** nombre + contraseÃ±a. Tus ajustes y perfiles de RAM/CPU se guardan cifrados en un archivo `.rmuprofile` dentro de tu carpeta en la nube (por defecto `OneDrive\RobloxManagerUltimate`). TambiÃ©n puedes usar Google Drive, Dropbox o un USB.
- **SincronizaciÃ³n automÃ¡tica:** cada cambio en Settings o Profiles se guarda a los ~3 s. Al arrancar, si otro PC guardÃ³ algo mÃ¡s nuevo, se aplica aquÃ­.
- **Reinstalar u otro PC:** abre App Account â†’ Â«Iniciar sesiÃ³nÂ» â†’ tu contraseÃ±a, y se restaura todo. Los perfiles se emparejan por nombre, asÃ­ que tus cuentas conservan el perfil asignado.
- **Nunca viajan:** las cuentas de Roblox, sus sesiones y las notas se quedan solo en ese PC.
- **Cifrado:** AES-256-GCM con una clave derivada de la contraseÃ±a (PBKDF2-SHA256, 600 000 iteraciones). El nombre del perfil va autenticado. La contraseÃ±a no se guarda; solo la clave derivada, protegida con DPAPI. **Si olvidas la contraseÃ±a no se puede recuperar.**
- **Sin servidores:** cada usuario guarda su archivo en su propia nube. Quien publique la app no tiene que mantener ni pagar ningÃºn servidor, ni custodia datos de nadie.
- **Exportar / Importar copia:** archivo cifrado con contraseÃ±a para quien no use nube, o como respaldo.

### Auto-reconectar (por cuenta) y unirse al servidor de otra cuenta
- Ambas leen el **registro del propio cliente de Roblox** (`%LOCALAPPDATA%\Roblox\logs`), solo lectura y por bloques. El registro se asocia a cada instancia por su hora de inicio.
- **DesconexiÃ³n real** = Â«Disconnection NotificationÂ» o Â«Client has been disconnectedÂ» **sin un nuevo Â«Joining gameÂ» en 45 s**. Los teletransportes de servidor registran el mismo aviso, pero vuelven a entrar en ~1 s y se ignoran (comprobado con registros reales).
- **TambiÃ©n reconecta si:** Roblox se cierra sin una peticiÃ³n de cierre de ventana (fallo), o la ventana no responde durante mÃ¡s de 2 minutos.
- **No reconecta si:** la cierras tÃº (evento Â«Type 35Â» = X / Alt+F4) o la cierras desde la app.
- **LÃ­mites:** un intento cada 90 s y 6 por hora por cuenta. Vuelve a entrar al mismo place.
- **Â«Unirse al servidor deâ€¦Â»** (Accounts): elige una instancia abierta, por ejemplo tu Main. Se rellenan su place y su JobId, sacados de Â«! Joining game '<JobId>' place <id>Â», para que las cuentas marcadas entren al mismo servidor.

### Playtime (horas jugadas, estilo Steam)
- Cuenta el tiempo de cada cuenta **mientras su instancia está dentro de un juego** (con ventana) y la app está abierta. Las instancias que solo están en la bandeja no cuentan, y cada cuenta se cuenta una vez aunque tenga varias instancias.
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
  4. Pon el Application ID en `DiscordPresenceService.BuiltInApplicationId` (ya configurado: `1578488702781493480`) (y, si quieres un botón «Descargar», la URL en `DownloadUrl`) y recompila. Cada usuario también puede poner un ID propio en Settings → Discord.
- El Application ID no es secreto: Discord solo lo usa para mostrar el nombre y el logo.

### Abrir y cerrar instancias
- **Abrir:** usa el deep link documentado `roblox://placeId=<id>` ([docs](https://create.roblox.com/docs/production/promotion/deeplinking)); Roblox lo marca como obsoleto en favor de los *share links*. Sin Place ID, abre roblox.com.
- **Cerrar:** envÃ­a `WM_SYSCOMMAND/SC_CLOSE`, igual que pulsar la X (Roblox ignora un `WM_CLOSE` simple, comprobado). El cliente actual se queda residente en la bandeja del sistema; esas instancias aparecen como Â«En segundo plano (bandeja)Â». Â«Forzar cierreÂ» pide confirmaciÃ³n y solo funciona sobre una instancia verificada de un ejecutable gestionado.

### Perfiles
Hay cuatro perfiles predefinidos (Low Resources, Balanced, Performance y Custom) que se pueden editar y duplicar. TambiÃ©n puedes crear, eliminar y asignar perfiles a una instancia o a todas. Si marcas un perfil como predeterminado, puede aplicarse automÃ¡ticamente a cada instancia nueva. Todo se guarda en SQLite.

### Base de datos
Tablas: `Accounts`, `Instances`, `Profiles`, `ResourceLimits` (historial de cambios), `Settings` y `PerformanceHistory`. La versiÃ³n del esquema se controla con `PRAGMA user_version` y migraciones ordenadas. Si se encuentra una base de datos incompatible, se renombra a `data.backup-<fecha>.db` (nunca se borra) y se crea una nueva.

## Seguridad y estabilidad
- `ProcessGuard` rechaza los PID 0 y 4, los procesos crÃ­ticos (csrss, lsass, svchost, explorerâ€¦), cualquier ejecutable dentro de `%WINDIR%` y la propia aplicaciÃ³n.
- La aplicaciÃ³n se ejecuta como `asInvoker` y solo pide elevaciÃ³n (UAC) para medir FPS.
- Todos los handles nativos se gestionan con `SafeHandle`, y las pruebas comprueban que no hay fugas.
- La monitorizaciÃ³n se hace en un hilo de fondo y las actualizaciones de la interfaz se agrupan para no bloquearla.
- Se registran las excepciones no controladas, y al salir (incluso tras un error fatal) se liberan Jobs, PDH y la sesiÃ³n ETW.
- Los registros diarios estÃ¡n en `logs\` y no contienen secretos.

## Pruebas (80, verificadas el 04/12/2026)
- **DetecciÃ³n:** identidad estable, altas y bajas, procesos protegidos y PID reutilizados.
- **RAM en uso (estilo RobloxMultiHub):** el tope mantiene la RAM bajo el lÃ­mite sin administrador mientras el proceso sigue reservando memoria; el modo ligero cambia la prioridad segÃºn el foco; el optimizador encuentra el mÃ­nimo de un Â«juegoÂ» que usa 300 MB y deja el proceso como estaba; la migraciÃ³n 5 corrige lÃ­mites peligrosos.
- **RAM:** el lÃ­mite estricto bloquea las asignaciones de verdad, se puede modificar y quitar, el lÃ­mite del Job funciona, se pide confirmaciÃ³n por debajo del uso actual, Â«solo avisarÂ» no impone nada y el Working Set se reporta como no estricto.
- **CPU:** el HARD_CAP reduce el tiempo de CPU medido; afinidad aplicada y restaurada.
- **RecuperaciÃ³n de errores:** procesos que ya terminaron, identidad falsificada, procesos crÃ­ticos, validaciones y cierre seguro.
- **Persistencia:** migraciones, perfiles, ajustes corruptos, notas cifradas y recuperaciÃ³n de una base de datos incompatible.
- **EstadÃ­sticas:** sistema, GPU, cÃ¡lculo de FPS y servicio de monitorizaciÃ³n.
- **Recursos nativos:** 2000 Jobs, 300 escaneos y 100 lecturas de GPU sin fugas de handles.
- **Gestor de cuentas:** ticket con CSRF y rotaciÃ³n de sesiÃ³n (servidor simulado), sesiÃ³n caducada, URI de lanzamiento, intÃ©rprete de enlaces, sesiÃ³n cifrada en reposo y guard de multi-instancia.
- **App Account y registros:** cifrado (contraseÃ±a correcta, incorrecta, datos o nombre manipulados), traspaso de ajustes y perfiles a una instalaciÃ³n vacÃ­a sin cuentas de Roblox, sustituciÃ³n conservando los ids, detecciÃ³n de desconexiones frente a teletransportes, lectura incremental con lÃ­neas a medias y asociaciÃ³n de registros por hora de inicio. AdemÃ¡s se comprobÃ³ de punta a punta (crear, reinstalar, iniciar sesiÃ³n, sincronizar entre dos PC, cerrar sesiÃ³n) y sobre los registros reales.
- **Playtime y Discord:** acumulación por cuenta y día con ventana de 2 semanas, cálculo a partir del historial (migración 7), formato de trama del IPC de Discord y JSON de la actividad (límites, solo botones https). También se probó contra el Discord real: reconoce la tubería y el saludo, y rechaza un ID ficticio.

Los lÃ­mites destructivos solo se prueban sobre `RobloxManager.TestHost.exe`, nunca sobre procesos de terceros ni del sistema.

### QuÃ© no estÃ¡ verificado automÃ¡ticamente
- **Login y lanzamiento con una cuenta real:** la ventana de login carga la pÃ¡gina oficial (comprobado), pero el inicio de sesiÃ³n y el ticket con una sesiÃ³n real no se han probado, porque requieren que inicies sesiÃ³n tÃº. El flujo del ticket sÃ­ estÃ¡ probado contra un servidor simulado.
- **Varias instancias a la vez:** no se ha probado de principio a fin. Durante la prueba habÃ­a un Roblox en la bandeja que ya tenÃ­a el mutex, y la app lo detectÃ³ correctamente como Â«bloqueadaÂ».
- **FPS con ETW:** necesita administrador, asÃ­ que no se ha probado de principio a fin. SÃ­ estÃ¡ probado el cÃ¡lculo con datos sintÃ©ticos y que el estado Â«requiere administradorÂ» se muestra bien.
- **LÃ­mites sobre un cliente real de Roblox:** solo se ha comprobado el lÃ­mite de CPU (03/12/2026). Roblox ya viene dentro de un Job de su lanzador; aun asÃ­, el Job anidado se aceptÃ³ y el tope del 50 % se verificÃ³ con Windows. Roblox siguiÃ³ en ejecuciÃ³n con el lÃ­mite, al quitarlo, al liberar el Job y 30 s despuÃ©s. El lÃ­mite estricto de RAM no se ha probado sobre Roblox, porque puede provocar que se cierre por falta de memoria.
- **Instalador:** se compila correctamente, pero no se ha ejecutado una instalaciÃ³n completa durante el desarrollo.

## DiagnÃ³stico para desarrolladores
Si defines `RMU_SNAPSHOT_DIR=<carpeta>`, la aplicaciÃ³n guarda una captura PNG de cada pÃ¡gina (Ãºtil para revisar la interfaz automÃ¡ticamente).

## Publicar la app
- **QuÃ© subir:** `artifacts\RobloxManagerUltimate-Setup-<versiÃ³n>.exe` (instalador) y/o el ZIP portable, por ejemplo como *Release* de GitHub. Ninguno necesita .NET instalado.
- **SmartScreen:** sin firma de cÃ³digo, Windows mostrarÃ¡ Â«Windows protegiÃ³ tu PCÂ» la primera vez (los usuarios pulsan Â«MÃ¡s informaciÃ³n â†’ Ejecutar de todas formasÂ»). Para evitarlo hace falta un certificado de firma de cÃ³digo.
- **Avisos para los usuarios:** la app no estÃ¡ afiliada a Roblox. Roblox no soporta oficialmente varias instancias a la vez y puede cambiar el cliente en cualquier actualizaciÃ³n. La sesiÃ³n guardada de cada cuenta equivale a tener la cuenta abierta; estÃ¡ cifrada para el usuario de Windows de ese PC.
- **Datos de cada usuario:** viven en su PC (`%LOCALAPPDATA%\RobloxManagerUltimate`) y, si crea un App Account, en su propia nube. NingÃºn servidor tuyo recibe nada.
