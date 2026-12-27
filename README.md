# Control de gastos

Aplicación para llevar deudas, abonos y gastos fijos por quincena, en Windows y Android, con los mismos datos en los dos.
Los programas están en la carpeta [versiones](versiones). Empiezan en blanco: no traen datos de nadie.

- **Windows:** `Instalador-ControlGastos-VN.exe`. No necesita administrador. `ControlGastos-VN.exe` es el mismo programa sin instalar.
- **Android 7 o superior:** `ControlGastos-VN.apk`. Android pedirá permiso para instalar apps de ese origen.

Se actualizan solas: buscan aquí una versión nueva al abrirse y comprueban su huella antes de instalarla.

## Sincronizar el PC y el celular

Cada persona usa su propio repositorio **privado** de GitHub; las apps se niegan a sincronizar con uno público.

1. Crea un repositorio privado llamado `Control_Gastos_Datos`.
2. Crea un token (*fine-grained*) con acceso solo a ese repositorio y permiso **Contents: Read and write**.
3. En Windows: **Sincronizar**, pega el token y **Conectar**.
4. En el celular: **Sincronizar**, pega el mismo token y **Conectar**.

Con la app abierta, los cambios pasan de un equipo al otro en unos segundos. Sin internet se guardan y se envían después.
El token es como una contraseña: no lo compartas ni lo subas a ningún repositorio.

Sin sincronizar, los datos se quedan solo en cada equipo (en Windows, en `Documentos\ControlGastos`).

## Versiones

### V9
- Pestaña "Total mes": lo que hay que pagar en cada quincena, sumando deudas y gastos fijos, y cuánto falta.

### V8
- La fecha de pago de cada quincena incluye el mes.

### V7
- La app de Android muestra su número de versión en el encabezado.
- La app de Android busca una versión nueva cada vez que se abre, no solo una vez por hora.

### V6
- Si el día 15 o 30 cae en fin de semana o festivo de Colombia, el rojo y el verde usan el día hábil anterior.
- Cada quincena muestra qué día se paga.

### V5
- Lo que toca pagar se pone en rojo al llegar el día 15 o 30, y en verde al registrar el pago.
- Botón para marcar como pagado un gasto fijo.

### V4
- Deudas y gastos separados por quincena, y filtro para ver solo la del 15 o la del 30.

### V3
- App para Android, con las mismas funciones que la de Windows.
- Sincronización entre equipos con un token de GitHub.
- Instalador para Windows.

### V2
- Actualización automática desde este repositorio.

### V1
- Deudas a cuotas, deudas de pago único con fecha fija y gastos fijos.
- Abonos con pago total, cuota fija u otro valor.
- Histórico de deudas pagadas y lista de todos los abonos.
- Resumen por quincena, total del mes y deuda pendiente.
- Respaldo diario automático de los datos.
