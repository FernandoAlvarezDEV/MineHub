# MineHub

Panel flotante para Windows 11 que se abre con **Ctrl + Shift + Bloq Mayús** (o una perilla / teclas de volumen) y reúne en un solo lugar:

- **Mezclador**: volumen por aplicación, dispositivos de salida y de entrada.
- **Spotify**: reproducción, canciones y listas (necesitas tu propia app de Spotify).
- **Bluetooth**: dispositivos, batería, conectar y emparejar.
- **Rendimiento**: CPU, RAM y GPUs con temperatura. Clic en un anillo abre el Administrador de tareas; al pasar el mouse muestra las apps que más consumen.
- **Notas**: un bloc de notas rápido que se guarda solo.

Además:

- Se abre en el monitor donde está el mouse.
- Se cierra solo tras unos segundos sin usarlo.
- Avisa cuando un audífono o mouse inalámbrico baja del 15 % y del 5 %, aunque el menú esté cerrado.

## Compilar

Solo hace falta Windows con .NET Framework 4.x (ya viene con Windows):

```powershell
.\build.ps1
```

El programa queda en `out\MineHub.exe`.

## Ajustes

Clic derecho en el icono de la bandeja:

- qué paneles se muestran;
- segundos antes de cerrarse;
- avisos de batería;
- iniciar con Windows.

Los ajustes, las notas y la sesión de Spotify se guardan en `%LOCALAPPDATA%\KnobMixer` y nunca se suben al repositorio.

## Spotify

1. Crea una app en [developer.spotify.com/dashboard](https://developer.spotify.com/dashboard).
2. Pon `http://127.0.0.1:8888/callback` como Redirect URI.
3. Elige *Conectar Spotify…* en el menú de la bandeja y pega el Client ID.

## Batería de mouse 2.4 GHz (opcional)

Si pones `WirelessBattery.exe` junto a `MineHub.exe`, MineHub también lee la batería de los mouse con receptor USB. Sin él, solo se ven los dispositivos Bluetooth. No forma parte de este repositorio.
