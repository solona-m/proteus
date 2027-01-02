# Proteus

<!--i18n-->
[English](../README.md) · [日本語](README.ja.md) · [Deutsch](README.de.md) · [Français](README.fr.md) · [简体中文](README.zh.md) · [한국어](README.ko.md) · **Español** · [Русский](README.ru.md)
<!--/i18n-->

Proteus es un plugin de Dalamud para FFXIV que ofrece las siguientes funciones:

- **Compón texturas de superposición.** Añade superposiciones sobre la piel y el equipo de tu personaje en tiempo real, para que puedas activarlas y desactivarlas como mods normales. Las superposiciones se aplican a todas las UV compatibles, como bibo/gen3/gen2/vanilla.
- **Haz que el equipo se ajuste solo al ponértelo.** Elige tu cuerpo y tu talla una vez por colección de Penumbra, y el equipo de torso, piernas, manos y pies, y los accesorios que cubren el cuerpo, como una chaqueta en un collar, se ajustan a él en cuanto te los pones.
- **Estudio.** Ofrece herramientas al estilo de Blender para manipular mallas directamente sobre tu personaje: corregir clipping, añadir efectos de viento y adaptar por lotes el equipo a muchos cuerpos en segundos.
- **Lleva mods sin renunciar a una ranura de equipo.** Una segunda piel tiene que dibujarse como un objeto, pero Proteus la esconde en algo que no estás usando — unas gafas invisibles, un anillo que no llevas puesto, o añadiéndola a los accesorios que sí llevas — así que tu glamour real queda intacto. No hay nada que configurar: elige el alojamiento por su cuenta y nunca te quita un objeto que llevas puesto.
- **Añade interruptores a cualquier pieza de cualquier mod, no solo a los de Proteus.** Cuando un mod suelda un lazo, un collar o una correa dentro de una geometría que su autor nunca hizo opcional, la pestaña **Estudio** puede separar esa pieza y darle un interruptor de verdad.
- **Da un matcap a cualquier parte de un mod.** En el **Estudio**, marca partes del equipo, los accesorios, el pelo, las colas, las orejas de Viera o los cuernos de Au Ra y dales un aspecto brillante, de cristal o de gema pintado a partir de la imagen de una esfera: del conjunto que viene con Proteus, de tus propias imágenes o de un mod de biblioteca de matcaps que tengas instalado. Ver [Matcaps](#matcaps).
- **Todas las tallas para otros cuerpos, de una sola vez.** El **Estudio** reajusta un mod entero a cada talla de los mods de cuerpo que marques, como Rue, YAB o Neolithe, y las guarda junto a las tallas propias del autor. Para un mod de mujer puede añadir versiones de hombre para TBSE y TBSE-X, en un grupo propio, **Cuerpo de hombre**, con Original por defecto. Ver [Todas las tallas para otros cuerpos](#todas-las-tallas-para-otros-cuerpos).
- **Lleva mods de pelo hechos para otra raza.** Muchos mods de pelo están hechos para una sola raza, así que en cualquier otra el juego muestra su propio peinado en su lugar. Proteus adapta el peinado del mod a la cabeza de tu raza y lo añade al mismo mod, físicas incluidas, así que simplemente funciona.
- **Haz que el pelo con mods quepa bajo los sombreros.** Proteus aplasta contra tu cabeza el pelo que cubriría un sombrero, para que el sombrero deje de atravesarlo. Está activado por defecto y solo actúa mientras llevas un sombrero puesto.
- **Ata tu look a los diseños de Glamourer.** Guarda un diseño y Proteus recuerda qué mods estaban activos, sus opciones y todos los colores; vuelve a aplicarlo y regresan. Por defecto solo se restauran los mods de Proteus; marca **Restaurar todos los mods del personaje** para recuperar también los demás. Ver [Vínculos](#vínculos).
- **Recolorea, haz brillar y guarda looks sin tocar ningún archivo.** El editor de colores tiñe cada región de una superposición, la hace brillar —incluso solo en la oscuridad— y la convierte en tela brillante. Guarda una combinación como preajuste y compártela como código o como archivo `.ptp`. Ver [Editor de colores](#editor-de-colores) y [Preajustes](#preajustes).
- **Convierte otros mods en mods de Proteus.** **Importar** convierte mods normales de Penumbra, paquetes de superposición de Onion, tatuajes luminosos de Atramentum Luminis, paquetes de piel emisiva y paquetes de texturas de ojos, y añade los preajustes que alguien haya compartido contigo. Ver [Importar](#importar).
- **Crea y comparte mods de superposición sin salir del juego.** **Crear** escribe un mod de superposición nuevo a partir de tus imágenes, tatuajes luminosos incluidos, y **Exportar** empaqueta cualquier mod de Proteus como `.pmp` para compartirlo. Ver [Crear](#crear) y [Exportar](#exportar).
- **Pon al día el equipo antiguo.** Proteus puede pasar el equipo hecho antes de Dawntrail a los sombreadores de Dawntrail, y apunta cada variante de una prenda que llevas al material de su mod, para que no recaiga en el del juego. Ver [Sombreadores del equipo](#sombreadores-del-equipo) y [Variantes del equipo](#variantes-del-equipo).


Si necesitas ayuda, consulta primero esta [guía de resolución de problemas](../TROUBLESHOOTING.md).
Después, únete a https://discord.gg/solona y pregunta en el canal #help. Esto es todavía muy nuevo, ¡pero corregiré los fallos lo antes posible!

Si eres creador y quieres hacer mods para Proteus, lee la [guía para creadores](../For%20Creators.md).

Cómo se usó y cómo no se usó la IA para hacer Proteus (no se usa ninguna IA en tiempo de ejecución en tu juego): [declaración de IA](AI-DECLARATION.es.md)

Los mods, el Discord, la ayuda y las descargas de Solona vienen con unas [Condiciones del servicio](../TERMS.md): nada de contenido de odio, racista ni de acoso, y nada sexual con personajes de aspecto infantil. Las condiciones están redactadas en inglés, y el texto en inglés es el que se aplica.

---

## Para usuarios

### Instalación

Añade este repositorio https://dl.solona.info/repo.json en la pestaña experimental de /xlplugins.
Guarda y busca Proteus en la ventana principal de /xlplugins.

> ¿Ya lo instalaste desde `raw.githubusercontent.com/solona-m/plugins/main/repo.json`? Eso sigue
> funcionando y siempre lo hará, pero la URL nueva es más fiable y no está sujeta a las
> limitaciones de GitHub.

Instala algunos mods de superposición hechos para Proteus, elige tus opciones y tu personaje se actualizará.

### Comandos de chat

| Comando | Qué hace |
|---------|-------------|
| `/proteus` | Abre o cierra la ventana de estado. |
| `/proteus config` | Abre la ventana de estado en Ajustes. |
| `/proteus refresh` | Recompone ahora, igual que el botón **Actualizar**. Útil en una macro. |
| `/proteus refresh full` | Primero lo reconstruye todo y luego recompone, igual que Mayús+clic en **Actualizar**. Más lento que una recomposición normal. |
| `/proteus refresh silent` | Cualquiera de los anteriores sin el mensaje en el chat. `full` y `silent` se pueden combinar. |

### Ventana de estado

Abre la ventana de estado con `/proteus`. Tiene siete pestañas, y el resultado de la última composición (texturas modificadas, mods usados, hace cuánto) aparece siempre en la parte inferior.

Tras una actualización, una ventana **Novedades de Proteus** se abre una vez para mostrar qué ha cambiado. No vuelve a abrirse hasta que haya algo nuevo.

#### Mods

Lista todos los mods de Penumbra que contienen un archivo Proteus. Haz clic en un encabezado de columna para ordenar por él. Pasa el ratón por el nombre de un mod para ver la imagen que su autor incluyó con él.

| Columna | Qué hace |
|--------|-------------|
| Act. | Activa o desactiva la composición de Proteus para ese mod. |
| Mod | El nombre visible del mod. Haz clic para saltar a ese mod en Penumbra. |
| Prio | Prioridad dentro de la pila de composición de Proteus. Los números más bajos van primero (capa inferior). Arrastra para cambiarla; Ctrl+clic para escribirla. |
| Preajuste | El aspecto guardado que lleva puesto este mod. Elige otro para cambiar sin abrir el editor de color. Muestra — en un mod que no tiene preajustes. |
| Colores | Abre el editor de colores de ese mod. Skindent, la sombra de contacto y la hendidura en los bordes de las correas, se ajusta ahí, en **Efectos**. |
| Vínculos | **Vincular a todos** guarda el mod tal como está ahora en todos tus vínculos. Mantén Ctrl o Mayús y haz clic en él. Consulta [Vínculos](#vínculos). |

Pulsa **Actualizar** para forzar una recomposición manual, o Mayús+clic para reconstruirlo todo primero. Proteus también recompone automáticamente cada vez que cambias una opción o un ajuste de Penumbra, cambias de equipo, o cambias de raza o de cuerpo.

#### Estudio

Edita los modelos de **cualquier** mod que tengas instalado, no solo los de Proteus, incluidas las prendas de los paquetes que hayas importado. Puedes remodelar la ropa para que tu cuerpo deje de asomar a través de ella, mover o cambiar el tamaño de partes de ella, reajustarla a otro cuerpo, pintar dónde la mece el viento, o separar una pieza tras su propio interruptor. Cada cambio se escribe en los archivos del propio mod, así que **sigue funcionando con Proteus apagado** y viaja con el mod si lo exportas.

Elige un mod y luego uno de sus modelos. La pestaña se abre en la pieza de torso que llevas puesta (o en las piernas si no hay ninguna), y los mods y modelos que llevas puestos aparecen primero, en verde. Hacer clic en una prenda de tu personaje abre su mod y su modelo, sea vanilla o con mods. Todas las listas de la pestaña se pueden buscar: escribe parte de un nombre para acotarla. Cuando un objeto trae un modelo distinto para cada raza, cada uno lleva el nombre de su raza para que puedas distinguirlos.

Elegir un modelo de la lista se lo pone a tu personaje: Proteus activa su opción en Penumbra (y el mod, si estaba desactivado) y, si no llevas la pieza, equipa un objeto que lo usa. Si algo impide que se vea, como otro mod con más prioridad, el Estudio lo dice. Elegir solo un mod no cambia nada de lo que llevas. Para abrir modelos sin ponértelos, desactiva **Ponerme lo que elija en el Estudio** en Ajustes.

Las herramientas están a la izquierda y los ajustes de la herramienta elegida a su lado, con las piezas del modelo tras un botón en la parte superior de los ajustes: al pulsarlo, la lista de piezas se abre como una columna a su lado y empuja el modelo a la derecha para que siga a la vista. Marca **Mostrar modelo** para tener una tercera columna con el modelo a la derecha.

El **equipo vanilla** que llevas puesto también aparece, marcado como *(vanilla)*. Se abre tal cual con cualquier herramienta, y no se guarda nada hasta que lo cambias: tu primer cambio lo copia a un mod propio con el nombre del objeto, *<Objeto> — Proteus edit*, y los cambios posteriores también van ahí. Si borras ese mod en Penumbra, no vuelve; abrir la pieza de nuevo no lo recrea. Con **Talla del cuerpo** elegida, guardar un reajuste crea en su lugar un mod propio, ver [Talla de cuerpo](#talla-de-cuerpo).

Las herramientas:

| Herramienta | Qué hace |
|------|-------------|
| Alternar piezas | Elige piezas del modelo y les da un interruptor. Consulta [Interruptores de piezas](#interruptores-de-piezas) más abajo. |
| Tirar afuera | Empuja la superficie hacia fuera, de modo que un cuerpo que asoma a través de una prenda vuelve a quedar cubierto. La tela se aleja en línea recta de la piel que tiene debajo. |
| Empujar adentro | El mismo pincel a la inversa, para ropa que queda demasiado separada del cuerpo. |
| Suavizar | Alisa la superficie: bultos que la ropa ya traía, o un tirón que quedó áspero. Como el relax de 3ds Max, encoge, así que las curvas se aplanan y la tela puede hundirse hacia el cuerpo. |
| Alisar | Elimina bultos y ondulaciones **sin** encoger: a diferencia de Suavizar, las curvas conservan su forma y la tela se mantiene separada del cuerpo. **Fuerza** fija lo rápido que actúa. |
| Agarrar | Presiona sobre la tela y arrastra: la tela alrededor del pincel sigue al ratón como si fuera goma, con más fuerza en el centro y sin borde duro. El tamaño del pincel fija cuánta tela acompaña, y Ctrl+Z deshace un agarre. |
| Puente | Pinta sobre un hueco, como la hendidura entre los glúteos o un pliegue, para estirar la tela recta por encima en lugar de que siga al cuerpo hacia dentro. Solo levanta. |
| Viento | Pinta cuánto mece el viento del juego la prenda, mostrado en rojo. Mantén Ctrl, o pon **Cantidad** a 0 %, para borrar. |
| Dirección del pelo | Para el pelo: peina un mechón de la raíz a la punta y su brillo seguirá las hebras. Mantén Ctrl para fundir unas hebras con otras. **Tomar de las UV** da a todo el pelo una dirección de partida, y **Brillo** lo hace todo más brillante, en cada opción del mod que comparte su textura, para que las direcciones se noten; con 0 vuelve el brillo del autor. |
| Matcaps | Da a las partes que marques un matcap: un aspecto brillante, de cristal o de gema pintado a partir de la imagen de una esfera. Ver [Matcaps](#matcaps) más abajo. |
| Mover | Arrastra una pieza, unos pocos polígonos o, con **Todo**, todas las piezas marcadas a la vez, con flechas: una flecha la mueve a lo largo de ese eje, un cuadrado por ese plano. Ver [Mover, girar y escalar](#mover-girar-y-escalar) más abajo. |
| Girar | Gira una pieza alrededor de su centro: arrastra un anillo de color para girarla sobre ese eje, o el anillo exterior para girarla respecto a tu vista. |
| Escalar | Agranda, encoge o estira una pieza alrededor de su centro: arrastra un tirador de color para estirarla a lo largo de ese eje, o presiona sobre la pieza y arrastra a la derecha para agrandarla, a la izquierda para encogerla. |
| Talla de cuerpo | Reajusta la prenda a otra talla de cuerpo, o a otro mod de cuerpo. Ver [Talla de cuerpo](#talla-de-cuerpo) más abajo. |

##### Uso del pincel

- **Pintas directamente sobre tu personaje**, y una prenda muestra cada trazo mientras lo pintas. Mantén **Alt** para mover la cámara. Marca **Mostrar modelo** para pintar en cambio sobre el modelo en la ventana: arrastra desde el fondo para girarlo, Mayús+arrastrar para moverlo, rueda para acercar.
- **Tamaño del pincel** baja hasta 1 mm. `[` y `]` lo cambian, y Mayús da pasos más finos. El efecto es más fuerte en el centro y se desvanece hasta nada en el borde; el alcance del pincel se dibuja como un arcoíris sobre la tela para que puedas verlo. Los pinceles trabajan al mismo ritmo con cualquier tasa de fotogramas. Para **Tirar afuera** y **Empujar adentro**, **Fuerza** es cuánto mueve la superficie el centro del pincel por cada cuarto de segundo que lo mantienes; para los demás pinceles es lo rápido que actúan. Lo normal es que baste con poco: la ropa solo tiene que separarse del cuerpo una fracción de milímetro, y siempre puedes volver a pintar el mismo sitio.
- **Límite** es lo máximo que los pinceles pueden alejar cualquier punto de donde lo puso el autor del mod. La pintura se detiene en el límite, así que un pincel mantenido no puede inflar la prenda. Súbelo para un cambio mayor.
- **Espejo izquierda/derecha** pinta los dos lados a la vez. Mover, Girar y Escalar también se reflejan.
- **La piel nunca se mueve.** Para que un pincel no toque ninguna otra cosa, bloquéala: Mayús+clic en la pieza sobre tu personaje o el modelo, o desmárcala en la lista de piezas. Una pieza bloqueada además se oculta, en el modelo y en tu personaje, así que los clics la atraviesan hasta lo que hay debajo: bloquea una falda para llegar a la ropa interior que cubre. Las costuras soldadas a una pieza bloqueada también se mantienen.
- **También funciona con el pelo.** El pelo, la cara, las orejas y la cola se redibujan al soltar, en lugar de mostrar el trazo mientras pintas.
- **Aplicar a otras tallas** copia la edición a los demás archivos del mod para la misma prenda, emparejados según dónde quedan sobre ella.

##### Guardado y deshacer

- Cada trazo se guarda en el mod un momento después de soltar. El primer guardado copia el modelo original en `Proteus/meshvolume-backup/` dentro del mod.
- **Deshacer trazo** (o Ctrl+Z) retira el último trazo. **Empezar de nuevo** descarta todos los trazos de este modelo.
- **Deshacer lo guardado** (mantén Ctrl o Mayús y haz clic) devuelve cada modelo que el pincel cambió en este mod exactamente a como lo hizo su autor. También devuelve las texturas de pelo que cambió **Brillo**.
- Los interruptores de piezas, el ajuste a sombreros y el pincel guardan cada uno su propia copia de seguridad. Si más de uno ha cambiado el mismo modelo, deshaz primero el más reciente. Proteus te avisa si lo intentas en otro orden.
- Los deslizadores de cuerpo de un modelo no siempre pueden seguir una edición. Cuando algunos puntos no pudieron moverse con ella, Proteus dice cuántos, y activar ese deslizador puede hacer que la ropa vuelva a atravesarse en algunos sitios.
- La mayoría de las mallas con mods no tienen canal de viento. El primer trazo de viento que se guarda añade uno, y ajusta los materiales de la prenda para que el viento pueda moverla. Los materiales que vienen del juego y no del mod no se pueden ajustar.
- **Tus amigos con un plugin de sincronización ven tus ediciones.** En cuanto un trazo se asienta y se guarda, quienes están emparejados contigo mediante un plugin de sincronización como PlayerSync o Lightless reciben la prenda editada en unos segundos, mientras el Estudio sigue abierto. Los trazos en curso siguen siendo privados. Si has bloqueado piezas, reaparecen unos segundos después de que dejes de trabajar para que pueda compartirse la prenda entera; pasar el ratón o pintar las vuelve a ocultar.

##### Matcaps

Un matcap es la imagen de una esfera iluminada; las partes toman su color de ella según hacia dónde miran, lo que facilita el cristal, las gemas, las perlas y el metal brillante. Marca las partes, elige un matcap y pulsa **Aplicar matcap**: las partes reciben un material propio (una malla nueva en el modelo, con el shader de reflejo del juego), escrito en el mod para que se vea con Proteus apagado. La piel no puede llevar uno.

- **Matcaps de Proteus**: un conjunto de matcaps que viene con Proteus. Se descarga una vez, la primera vez que abres Matcaps, y aparece en su propia fuente; tus propias imágenes con el mismo nombre se quedan como están. Incluye el pack de matcaps 23Minks de sivka.
- **Tus imágenes**: pon imágenes cuadradas de una esfera (PNG o JPG) en `Penumbra/Proteus/Matcaps` (**Abrir carpeta de matcaps**, o **Imágenes de matcap** en Ajustes), o en la carpeta `Proteus/Matcaps` propia de un mod. Cada una se convierte en una textura propia dentro del mod, así que una pieza puede llevar varios matcaps distintos, hasta los 10 materiales que admite un modelo, de los que un reajuste también necesita algunos para uñas y ropa interior.
- **Mods de biblioteca**: se encuentran y listan los mods instalados con una selección de matcaps para una textura compartida (como la [MatCap Library](https://westlaketeamods.carrd.co/) de Westlaketea). Elegir uno hace que las partes usen la textura de la biblioteca y selecciona esa opción en tu colección; las texturas de la biblioteca nunca se copian a tu mod, así que quien reciba el mod también necesita la biblioteca. Cada ranura muestra un solo matcap a la vez. Una biblioteca desactivada solo se activa cuando lo confirmas, porque eso también activa sus otros archivos.
- **El pelo** funciona, y también las otras opciones de cuerpo del mod en la misma ruta cuyas partes coinciden. **Los cuernos de Au Ra** forman parte del modelo de la cara: abre tu mod de cara, o tu propia cara en Matcaps, y solo se pueden marcar los cuernos; los sombreros los siguen ocultando y el color de cuernos deja de aplicarse a los que llevan matcap. Una superposición facial sigue funcionando: Proteus la vuelve a dibujar a partir de la cara editada. **Las orejas de Viera** también funcionan. **Las colas** también funcionan. También las adaptaciones que Proteus hace de un peinado a otras razas: Proteus deja entonces esa adaptación como está cuando el peinado cambia, y no rehace por sí solo las de otras razas que comparten su material, hasta que deshagas el matcap.
- Para cambiar un matcap, marca partes que ya lo tienen, elige otro del mismo tipo (una imagen por otra, una opción de biblioteca por otra) y pulsa **Aplicar matcap**: cambia en todos los sitios donde se usa, sin volver a dividir. Haz clic en un matcap para verlo antes en tu personaje (equipo y accesorios); no se guarda nada hasta que pulses **Aplicar matcap**. **Deshacer matcaps en este modelo** (mantén Ctrl o Mayús y haz clic) deja cada archivo de modelo exactamente como estaba y quita todo lo que Proteus añadió. Si el autor actualiza el modelo, el matcap antiguo aparece como ya no usado; **Olvidar** lo recoge.

##### Mover, girar y escalar

**Mover**, **Girar** y **Escalar** trabajan sobre una pieza elegida de la prenda en lugar de pintar. Haz clic en una pieza de tu personaje o en la vista del modelo, o elígela en la lista de piezas, y luego arrastra los tiradores que hay en su centro. Mantén **Alt** para mover la cámara mientras trabajas sobre tu personaje. Cada cambio se guarda al soltar, y **Deshacer movimiento** retira el último.

- **Piezas enteras, Polígonos o Todo.** Por defecto mueves piezas enteras. Cambia a **Polígonos** para trabajar sobre unos pocos polígonos: haz clic en uno para seleccionarlo, Mayús-clic para añadir o quitar uno, y **Ampliar** o **Reducir** la selección un anillo cada vez. Elegir una pieza en la lista selecciona todos sus polígonos, y **Limpiar** vacía la selección. Cambia a **Todo** para mover, girar o escalar juntas todas las piezas marcadas del modelo abierto, como una sola: desmarca una pieza en la lista para dejarla donde está. Nada cercano la sigue y nada se refleja, la piel solo se mueve con Mover también la piel, y un punto soldado a una pieza desmarcada se queda.
- **Mover las piezas contiguas** deja que la tela de alrededor acompañe a lo que mueves, menos cuanto más lejos está, para que la prenda se doble en lugar de rasgarse. **Caída** fija hasta dónde llega. Con polígonos, la caída se mide a lo largo de la superficie, así que solo acompaña la tela unida a tu selección: una pieza aparte que simplemente queda cerca no se mueve. Con **Mover las piezas contiguas** desactivado solo se mueve tu selección, aunque los puntos que comparte exactamente con una vecina se mueven igualmente para que las costuras sigan cerradas.
- **Espejo izquierda/derecha** mueve, gira o escala a la vez, de forma reflejada, la tela correspondiente del otro lado del cuerpo. Una pieza que es su propio reflejo, como un sujetador entero o una gargantilla, se mueve como una sola pieza y se queda centrada, así que se omiten los movimientos y giros laterales. Los puntos sin pareja en el otro lado se mueven igualmente en su lado, y un solo **Deshacer movimiento** deshace ambos lados.
- **La piel y las piezas bloqueadas nunca se mueven.** Desbloquea una pieza bajo un pincel para poder moverla.
- Una pieza movida sigue respondiendo a los huesos para los que se hizo, así que una pieza alejada de ellos puede doblarse de forma extraña en las poses.

##### Talla de cuerpo

**Talla de cuerpo** reajusta una prenda hecha para un cuerpo sobre otro: otra talla del mismo mod de cuerpo (Neolithe XS a L), o un mod de cuerpo distinto (Neolithe a Rue, TBSE a TBSE-X).

**Los dos mods de cuerpo tienen que estar instalados en Penumbra**: aquel para el que se hizo la prenda y aquel sobre el que la reajustas. No hace falta que estén activados. Proteus mide cuánto hay que desplazar cada punto de la prenda comparando los archivos de modelo de ambos cuerpos, así que los necesita los dos en disco. La talla para la que se hizo la prenda también tiene que ser una de las opciones de ese mod.

**Todas las tallas para otros cuerpos** aparece primero y trabaja sobre el mod entero de una vez; consulta [más abajo](#todas-las-tallas-para-otros-cuerpos). Para ajustar una sola pieza, abre debajo **Ajustar solo esta pieza a la talla que elijas**:

1. Abre el modelo de la prenda en el Estudio, elige **Talla del cuerpo** y abre esa sección. La primera vez aparecen unos consejos; vuelven cuando cambian.
2. En **Hecho para**, elige el mod de cuerpo para el que se hizo la prenda y luego su talla. Proteus adivina la talla por ti y dice cuán seguro está.
3. En **Ajustar a**, elige el mod de cuerpo y una o más tallas. Empiezan en el cuerpo que llevas puesto. Marca varias tallas para hacerlas todas de una vez.
4. Pulsa **Ajustar y previsualizar** para ver el resultado sobre tu personaje. Cuando esté bien, pulsa **Guardar como opción nueva** (o **Guardar *N* tallas como opciones nuevas**). No se conserva nada hasta que guardas.
5. **Guardar en** elige adónde va. **Este mod** lo añade al propio mod de la prenda, por defecto en el grupo que ya contiene las tallas del autor (**Guardar en el grupo** lo cambia), pero la próxima actualización del autor lo quitará. **Un mod nuevo** lo guarda en un mod propio que sobrevive a las actualizaciones. En ambos casos sigue funcionando con Proteus apagado.

Los mods que crea Proteus, para los reajustes y para el equipo vanilla editado, se agrupan en una carpeta **Ampliaciones de Proteus** en la lista de mods de Penumbra.

Conviene saber:

- **Usar la piel del cuerpo nuevo** está activado por defecto: la piel propia de la prenda, para cada parte del cuerpo que se redimensiona, se sustituye por la del cuerpo nuevo, de modo que case con el resto de ti. Desmárcalo para redimensionar en su lugar la piel que trae la prenda, lo que conserva el realce o el skindent que le dio el autor.
- **Quitar la piel oculta**, activado por defecto, omite la piel nueva allí donde el autor borró la suya, normalmente bajo la tela. Desactívalo si un reajuste deja agujeros. Solo se aplica mientras **Usar la piel del cuerpo nuevo** está activado.
- **Añadir los piercings del nuevo cuerpo** desactivado por defecto, trae los piercings del nuevo cuerpo con su piel, donde la prenda muestra esa piel. Las uñas siempre se incluyen. Solo se aplica mientras **Usar la piel del cuerpo nuevo** está activado.
- **Conservar el vello púbico del nuevo cuerpo** desactivado por defecto, trae el vello púbico del nuevo cuerpo (su malla de la entrepierna y el vello, cualquier material del cuerpo con «pube» en el nombre) con su piel, donde la prenda muestra esa piel y ninguna tela la cubre. Solo se aplica mientras **Usar la piel del cuerpo nuevo** está activado.
- **Un pene bajo ropa que lo cubre se convierte en un bulto liso.** Cuando la prenda cubre la entrepierna de un cuerpo con pene, el pene se omite y en su lugar se dibuja un bulto liso y sin detalles, así que pantalones y bragas se ajustan a él. Funciona con las piernas de The Body SE (TBSE) y TBSE-X a las que el bulto se ajusta (no con las opciones en erección de TBSE-X); en otros cuerpos el reajuste se hace como antes. El bulto es obra de la propia dueña de Proteus, viene con Proteus y se guarda en la prenda reajustada. <!-- bulge -->
- **Sacar la tela del cuerpo** empuja hacia fuera toda la tela enterrada, no solo la que enterró el reajuste. Úsalo si el cuerpo se transparenta, por ejemplo con unas medias que traen su propia piel de piernas. Desactivado por defecto, porque los autores a menudo esconden tela bajo la piel a propósito. En las prendas superiores propias del juego siempre está activado mientras **Usar la piel del cuerpo nuevo** está activado, como en el reajuste automático.
- **Mantener forma** mueve enteras las piezas rígidas (anillos, hebillas, cadenas) en lugar de doblarlas. Las piezas pequeñas y cerradas empiezan marcadas. Una pieza que se hundiría en el nuevo cuerpo se dobla con él en su lugar.
- **Los zapatos y guantes conservan sus propios pies y manos.** Con **Conservar sus propios pies** (o **manos**) marcado, como viene por defecto, el pie se queda exactamente como lo hizo su autor, tacón incluido, y solo se reajusta la pierna que alcanza el zapato, con la talla de las piernas (en los guantes, el brazo con la del pecho). Los pies van solos. Un zapato que no llega a ninguna pierna conserva su forma y solo se redibuja su piel, guardado como «*Cuerpo* — skin». Desmárcalo para reajustar el zapato entero como antes.
- **Las piezas que cubren más de una parte**, como un vestido largo sobre las piernas, toman una talla para cada parte en **Otras partes del cuerpo**. Elige **Ninguna (dejar fuera esta parte)** para omitir una. Cada una de esas partes también puede ir a su propio **Ajustar al cuerpo**. Un vestido cuya piel se queda en su pecho puede mantener su pecho en el cuerpo para el que se hizo mientras sus piernas pasan a otro, con la piel del nuevo cuerpo; el Studio avisa cuando una prenda no puede. Para otras partes, la parte propia de la prenda también tiene que salir del cuerpo para el que se hizo.
- **Desmarca una pieza** en la lista de piezas para dejarla exactamente donde la puso el autor.
- **El equipo que el juego no trae para tu raza**, como las piezas hechas solo para hombres, también se puede reajustar: Proteus crea primero un modelo para tu raza a partir del que existe. El equipo hecho solo para tu raza, como el conjunto Auri de los Au Ra, se reajusta en la forma midlander para la que están hechos los cuerpos, como lo deforma el juego, y se guarda de nuevo para tu raza.
- **Ajustar para** otra raza del mismo sexo que la prenda. Si el mod de cuerpo al que reajustas tiene un cuerpo para otra raza, como **M Highlander** de TBSE-X, **Ajustar para** lo muestra. Al elegirlo, Proteus crea a partir de este el modelo propio de esa raza, como lo deforma el juego, lo reajusta al cuerpo de esa raza y lo guarda donde esa raza lo carga, juegues con quien juegues. Este modelo queda como está. También funciona al revés: un mod con solo un modelo Highlander se puede reajustar para Midlander, y toda raza de ese sexo sin modelo propio para la prenda llevará también ese ajuste. Si el mod ya tiene su propio modelo para esa raza, Proteus lo avisa y ofrece abrirlo; si reajustas igualmente, el ajuste guardado ocupa su lugar mientras esté activado. El reajuste automático al equipar sigue conservando el modelo del autor para esa raza; se sustituye desde Studio. El conjunto de tallas también lo conserva, salvo que esté marcado **TBSE (para hombres)** o **TBSE-X (para hombres)** y ningún archivo del modelo de hombre del autor se pueda leer como modelo en absoluto (falta, cero bytes o dañado): entonces la versión de hombre hecha desde la pieza de mujer lo sustituye donde se elija un cuerpo de hombre en **Cuerpo de hombre**, y **Revisar en el juego** lo dice. Un modelo de hombre que el conjunto de tallas puede leer siempre se conserva, aunque no sepa sobre qué cuerpo se hizo; con un cuerpo elegido en **Hecho para**, nunca recurre a esto.
- **El equipo vanilla** se reajusta de la misma forma. No tiene un mod en el que guardarse, así que al guardar se crea un mod nuevo con el reajuste y una opción **Original**.
- Retócalo después con los demás pinceles, como **Tirar afuera**, y usa **Mover** para las piezas rígidas. Reajusta desde la talla del autor más cercana a la que quieres; las tallas para otros cuerpos de abajo lo hacen por ti.
- **Entre mods de cuerpo**, la prenda toma además los pesos de hueso del cuerpo nuevo allí donde los dos cuerpos difieren, para que se mueva con la física del cuerpo nuevo. Donde coinciden, se conserva el pesado del autor. Las cadenas de falda y los demás huesos propios de la prenda no se tocan nunca.
- **La piel de los dos cuerpos tiene que compartir una disposición de texturas**, o usar una que Proteus sepa convertir (bibo, gen3 y gen2). Los cuerpos masculinos y femeninos solo se reajustan entre sí con **Ajustar para**, más abajo.
- **El otro sexo** también se puede elegir en **Ajustar para**. Una prenda de torso o piernas Midlander puede reajustarse para Midlander del otro sexo cuando el mod de cuerpo al que reajustas tiene cuerpos de ese sexo. Los zapatos y guantes de mujer Midlander también pueden reajustarse para hombres Midlander: el pie o la mano se quedan como están y solo se reajusta la pierna o el brazo, sobre las piernas o el torso del cuerpo de hombre. En un zapato o guante de hombre que solo es el modelo del juego, el panel ofrece abrir el modelo de mujer del autor con Midlander M ya elegido. Elige en **Cuerpo original** el mod de cuerpo para el que se hizo la prenda. Los cuerpos se emparejan con los mapas de cuerpo bibo↔TBSE, así que solo los cuerpos de mujer con la distribución de Bibo+ o del juego se emparejan con cuerpos de hombre con la distribución de TBSE o del juego. Un reajuste nunca se rechaza por caras dobladas: cuántas se doblaron se muestra a su lado en el color de aviso, porque una cara doblada se ve como un agujero en el juego, así que revisa esas zonas antes de compartirlo. Toda raza sin modelo propio que recae en el modelo guardado también lo lleva. El reajuste automático nunca cruza de sexo; el conjunto de tallas sí, para un mod de mujer (ver abajo). El equipo del propio juego cambia de sexo solo en las piernas de mujer: pueden reajustarse para hombres Midlander desde el **Cuerpo vanilla**. El juego tiene su propio modelo de hombre para la mayoría de los objetos, así que el panel avisa de que el reajuste guardado lo sustituye mientras su nuevo mod esté activado y ofrece abrir el modelo de hombre del juego en su lugar.
- **Los huesos que le faltan al esqueleto de la raza** no detienen **Ajustar para**. Una prenda montada sobre un esqueleto de físicas de mujer (YAS) puede reajustarse para hombres, sobre IVCS o el esqueleto del juego: cada hueso que el esqueleto de la raza no tiene pasa al más cercano que sí tiene, como los huesos de glúteos de YAS a los de IVCS. El panel enumera cada hueso movido; esas partes se mueven entonces con ese hueso en lugar de por su cuenta. Los huesos que solo tiene el esqueleto personalizado de tu colección se conservan, y el panel avisa de que quien no tenga ese esqueleto verá esas partes descolocadas.
- **Las claves de forma se pierden** cuando se sustituye la piel o la prenda pasa de un mod de cuerpo a otro. Proteus te avisa cuando ocurre.
- **Quitar el último reajuste** (mantén Ctrl o Mayús y haz clic) saca del mod una talla guardada.
- Solo se reajusta el nivel de detalle más alto, así que la talla antigua puede verse a gran distancia.

##### Todas las tallas para otros cuerpos

En la parte superior de **Talla del cuerpo**, **Todas las tallas para otros cuerpos** trabaja sobre un mod entero de una vez. Marca los mods de cuerpo que quieras, pulsa **Añadir las tallas**, y cada talla de esos cuerpos se reajusta desde la talla del autor más cercana a ella (las demás piezas del conjunto en esa opción, desde la misma talla) y se guarda junto a las tallas propias del autor como «Rue S», «YAB Buff L», etc.

- **Usar la versión YAS de un cuerpo cuando la tenga** da a Rue, YAB y Tre sus tallas de Yet Another Skeleton. Una pieza que ya tiene pesos de YAS recibe siempre tallas YAS. El ajuste de talla del Studio sigue la misma casilla: una talla elegida de un mod de cuerpo que trae su versión YAS (las tallas Yiggle de LavaBod+) se ajusta a esa versión, y cada ajuste pone la tela en los mismos huesos del busto que la piel de debajo.
- **Hecho para** es el cuerpo para el que se hizo el mod. Para el torso y las piernas, lo que elijas se usa siempre, incluso en una pieza con muy poca piel; solo una talla cuya piel es claramente la de otro cuerpo se queda en ese, como en un mod que trae tallas para varios cuerpos. Déjalo en **Detectarlo** si no lo sabes. Elígelo cuando la lista de lo omitido diga que no se pudo saber para qué cuerpo se hizo una pieza, con un mod hecho para una versión antigua de un cuerpo (por ejemplo, Bibo+ antes de Dawntrail) o con una bota sin piel. Una pieza de pecho o de piernas que no muestra su talla se toma como la talla que indica el nombre de su opción (Small como S, etc.); si no, como la que elijas debajo, en **Su talla**; y si no, como la más cercana, como mejor suposición. Una pieza de hombre que en realidad es el modelo de mujer se hace a partir del de mujer cuando el cuerpo elegido solo tiene modelos de mujer. **Revisar en el juego** lo dice en cada caso. Una bota sin piel se guía por dónde queda su caña, luego por el nombre de su opción y luego por **Su talla**.
- **Incluir zapatos y guantes**, activado por defecto, también da tallas a los zapatos y guantes del mod, conservando sus propios pies y manos: los zapatos reciben las tallas de las piernas («Rue WC», «YAB SC»), los guantes una opción por cuerpo. Un zapato o guante en el mismo grupo de tallas que el pecho o las piernas del conjunto se suma a las tallas que hizo esa pieza, así que una sola elección viste todo el conjunto. Uno que no llega a ninguna pierna ni brazo solo redibuja su piel, y solo donde el cuerpo nuevo dibuja la piel de otra forma. Uno que comparte grupo con una pieza a la que no puede seguir (guantes junto a piernas, o zapatos y guantes sin torso) se deja como está, con una nota. Desactivada, no reciben tallas ni versiones de hombre, y el conjunto de tallas los nombra bajo la casilla y en sus notas. Para los zapatos y guantes que solo tienen modelo de hombre, que el juego también dibuja en las mujeres, se ofrecen los cuerpos de mujer como **Rue (para mujeres)**, etc.: márcalos para añadir modelos de mujer. Los hombres conservan el modelo del autor.
- **Añadir los piercings de los nuevos cuerpos** desactivado por defecto, añade los piercings de cada cuerpo a las tallas que hace. Las uñas siempre se incluyen. Las tallas ya hechas solo cambian cuando se vuelven a hacer.
- **Conservar el vello púbico de los nuevos cuerpos** desactivado por defecto, añade el vello púbico de cada cuerpo a las tallas que crea, donde la pieza muestra esa piel y ninguna tela la cubre. Las tallas ya hechas solo cambian cuando se vuelven a hacer.
- **Conservar la piel oculta** desactivado por defecto, pone entera la piel de cada cuerpo donde el autor borró la suya y recupera la piel que falta bajo la tela o a su alrededor. La piel conservada puede asomar a través de la tela ajustada. Los zapatos y guantes siempre se recortan. Las tallas ya hechas solo cambian cuando se vuelven a hacer.
- Las tallas que el mod ya tiene no se tocan. Marca **Rehacer las tallas que Proteus añadió antes** para volver a hacer las que hizo Proteus; las tallas propias del autor no se tocan nunca. Si lo usaste con una versión anterior de Proteus, márcalo una vez: aquellas tallas se hicieron desde la primera talla del autor.
- Se ejecuta en segundo plano y puede tardar unos minutos en un mod grande. **Detener** conserva las tallas ya guardadas. Al terminar, enumera lo que tuvo que dejar fuera y por qué.
- **TBSE (para hombres)** y **TBSE-X (para hombres)** se ofrecen para un mod de mujer. Cada pieza de torso y piernas de mujer recibe una versión de hombre, reajustada para hombres Midlander con los mapas de cuerpo bibo↔TBSE (se descargan la primera vez que hacen falta) desde la talla del autor cuyo cuerpo, doblado a forma de hombre, queda más cerca del suyo. Se guardan en un grupo propio, **Cuerpo de hombre**, con Original por defecto, así que las tallas de mujer quedan como están; toda raza de hombre sin modelo propio para la pieza también las lleva. Sus zapatos y guantes de mujer también reciben versión de hombre, reajustados por sus piernas o brazos; uno sin piel de la que leer un cuerpo se lee sobre el cuerpo de **Hecho para**, si no sobre el cuerpo en el que se apoya su tela, y si no sobre el del propio juego; **Revisar en el juego** avisa cuando fue el del juego o cuando su tela queda lejos del cuerpo leído. Una pieza que el autor ya hizo para hombres conserva la suya —un modelo de hombre que solo es el del juego (o una copia suya que TexTools empaqueta para cada raza junto al modelo de mujer del autor) no cuenta— y no se usan tallas hechas sobre cuerpos gen3. Si las opciones del autor son variantes de una talla, como SFW y NSFW, los hombres reciben una versión, y **Revisar en el juego** dice de cuál se hizo; también lista las caras dobladas y los huesos movidos de cada versión. Una versión que empareja menos del 90 % del cuerpo se deja fuera. Las piernas hechas sobre un cuerpo desnudo, cuya entrepierna no tiene sitio en las piernas SFW de TBSE, se reajustan en su lugar a las piernas Gen A de TBSE, y se siguen guardando en TBSE. TBSE-X hace lo mismo con sus piernas Flaccid M A, guardadas en TBSE-X. Estas casillas se recuerdan aparte de TBSE y TBSE-X para mods de hombre. La única excepción a conservar el modelo de hombre del autor: cuando ningún archivo suyo se puede leer como modelo en absoluto, la pieza de mujer recibe una versión de hombre de todos modos (nunca con un cuerpo elegido en **Hecho para**), y **Revisar en el juego** dice que sustituye al modelo del autor; una pasada posterior que deja el modelo del autor avisa cuando una versión así sigue por encima.
- La lista son los mods de cuerpo instalados en Penumbra, y solo se ofrecen los de las razas y partes que viste el mod. Rue, YAB, Bibo+, Tre, Neolithe, Rosaline, TBSE y TBSE-X tienen listas de tallas propias en Proteus. Cualquier otro mod de cuerpo saca sus tallas de sus opciones: de XS a XL donde las opciones llevan el nombre de una talla (una variante de cada una, todas sobre un mismo esqueleto), o si no, la opción con la que empieza. Pasa el ratón sobre su nombre para ver de qué opción sale cada talla. Sus tallas se guardan con el nombre de su carpeta de Penumbra, como «Mi Cuerpo S» para una carpeta llamada «Mi Cuerpo», o solo «Mi Cuerpo» si el cuerpo tiene una sola talla. Si cambias el nombre de esa carpeta, para Proteus es un cuerpo nuevo, así que una ejecución posterior vuelve a añadir sus tallas con el nombre nuevo. El equipo propio del juego no tiene un mod al que añadir tallas, así que esto no aparece para él.

##### Interruptores de piezas

**Alternar piezas** saca una pieza de geometría del modelo de un mod y la pone tras un interruptor: un lazo, un collar, una correa que el autor soldó a una malla siempre visible.

El interruptor se escribe dentro del propio mod como una opción normal de Penumbra, así que aparece en los ajustes de ese mod.

Las piezas del modelo se listan con su número de triángulos. Haz clic en una pieza sobre tu personaje o en la vista del modelo para marcarla. Marca las piezas que debe ocultar un interruptor, dale un nombre y pulsa **Crear un interruptor con las piezas marcadas**. Prepara todos los que quieras y luego pulsa **Escribir los interruptores en el mod**.

Cosas que conviene saber:

- **Diez interruptores por objeto.** Es el límite del juego, no de Proteus. Si un autor ya los ha gastado todos, la pestaña lo indica y no te deja añadir más.
- **Solo equipo y accesorios.** En los demás tipos de modelo no hay nada a lo que enganchar un interruptor.
- **Una pieza que el autor ya hace opcional también admite el tuyo.** Los dos se acumulan: la pieza solo se muestra cuando ambos están activados.
- **Los paquetes importados también admiten interruptores.** Una prenda de un paquete que hayas traído con **Importar** recibe su interruptor igual que las demás.
- **Es reversible.** Se conservan los modelos originales, así que **Deshacer: restaurar los modelos originales** (mantén Ctrl o Mayús y haz clic) deja el mod exactamente como estaba y elimina el grupo de opciones.
- Si un objeto tiene varios archivos de modelo con las piezas dispuestas de forma distinta, Proteus edita solo aquellos en los que el interruptor encaja correctamente y te dice cuáles dejó en paz, en vez de adivinar y tocar la geometría equivocada.

#### Vínculos

Ata toda tu configuración de Proteus — qué mods están activos, sus prioridades y opciones, y todos sus colores — a un diseño de Glamourer. **Vincular el estado de Proteus a los diseños de Glamourer** está activado por defecto.

Guardar un diseño captura con él el estado actual: todos los mods de tu personaje, no solo los de Proteus, más todos los colores de Proteus. Aplicar ese diseño más tarde lo restaura. Los colores y los ajustes de capa se restauran como una superposición en vivo, así que los archivos del propio mod nunca se reescriben. Cada vínculo enumera los mods que restaura; **Aplicar** restaura uno al momento sin pasar por Glamourer, y **Desvincular** lo olvida sin tocar el diseño.

Mientras un vínculo está activo, los cambios en el editor de colores se previsualizan al instante pero **no** se guardan hasta que pulsas **Actualizar** junto a ese diseño en la pestaña Vínculos, lo que pliega todo lo que hay en pantalla de vuelta a ese diseño. Volver a aplicar el diseño en Glamourer descarta los cambios que no hayas guardado, incluido **Restaurar valores predeterminados**, y restaura lo que guarda el vínculo: pulsa antes **Actualizar** para conservarlos. Eso incluye aplicarlo después de cambiar el diseño en Glamourer mientras no llevabas puesta esa versión. Un vínculo no cubre ajustes de todo el mod ni globales (Cuerpos, Superposición gen2/vanilla, Superposición en hombres, Skindent/AO, Geometría, densidad de la puntera) ni los cambios que hagas en mods que no capturó; esos se quedan como están (los mods de Proteus que no capturó se siguen desactivando, salvo que incluyan contenido propio).

| Opción | Qué hace |
|--------|-------------|
| Seguir la automatización de Glamourer | Restaura un vínculo cuando la automatización de Glamourer aplica su diseño al cambiar de equipo guardado o de trabajo. Activado por defecto. Solo restaura, nunca borra. |
| Restaurar todos los mods del personaje | Restaura también los demás mods que estaban activos en tu personaje cuando se guardó el diseño, apaga los que no lo estaban, y sube los mods del diseño por encima de todo aquello con lo que entren en conflicto. Desactivado por defecto: solo se restauran los mods de Proteus. Los demás mods se sujetan con ajustes temporales de Penumbra, así que tu colección no se modifica, y el aviso de Penumbra sobre un mod sujeto te deja soltar esa sujeción concreta. |
| Vaciar las ranuras que el diseño no fija | Al aplicar un diseño vinculado, vacía las ranuras de equipo y de gafas que no fija y apaga los paquetes importados que no capturó, para que no queden restos del look anterior. Desactivado por defecto. No se usa en la automatización, y las armas y la ranura que aloja una segunda piel se dejan en paz. |

Un diseño guardado antes de que los vínculos capturaran el personaje entero se marca como **Solo mods de Proteus**. Aplícalo y pulsa **Actualizar** para capturar el resto.

**Vincular a todos**, en cada fila de la pestaña Mods, guarda ese único mod tal como está ahora en todos los vínculos de diseño a la vez: activado o no, prioridad, opciones, colores y ajustes de capa. Mantén Ctrl o Mayús y haz clic en él. Los vínculos de equipo que ya traen el mod también se actualizan, y no se omiten los vínculos de una función desactivada. El mod no se añade a los vínculos de equipo que no lo traen, así que una pieza que apaga los mods de Proteus sin marcar sigue apagando este.

No hay botón para deshacer, pero los archivos tal como estaban antes del último uso se conservan en la carpeta de configuración de Proteus, `%APPDATA%\XIVLauncher\pluginConfigs\Proteus`, como `design_bindings.json.before-bind-to-all.bak` y `gear_bindings.json.before-bind-to-all.bak`. Para volver atrás, cierra el juego y ponlos en el lugar de los originales.

#### Vínculos de equipo

Vincula mods de Proteus a una sola pieza de equipo, para que, por ejemplo, unos pantalones cortos vengan siempre con las mismas medias. Ponte la pieza, pulsa **Vincular una pieza puesta…** en la pestaña Vínculos y marca los mods de Proteus que debe traer: sus ajustes, opciones y colores se guardan tal como están ahora. A partir de entonces, ponerte esa pieza los aplica, y quitártela los apaga. Un mod que ya tuvieras activado al ponerte la pieza vuelve, en cambio, a como estaba. **Apagar también los mods de Proteus no marcados mientras la lleves** apaga el resto para esa pieza. Un diseño vinculado siempre tiene prioridad: mientras haya uno activo, el vínculo de una pieza espera hasta que cambies esa pieza tú mismo. Los vínculos se comparten entre todos tus personajes.

| Opción | Qué hace |
|--------|-------------|
| Las piezas de equipo traen sus mods de Proteus | Activa los vínculos de equipo. Desactivado por defecto. Si dos piezas puestas vinculan el mismo mod, gana la última que te pusiste. |

#### Crear

Crea un mod de superposición básico sin salir del juego. Dale un nombre, un autor y elige al menos una textura (difusa, máscara, normales o índice). El material objetivo se rellena solo a partir del cuerpo que llevas puesto; puedes elegir otro material equipado en la lista desplegable o escribir una ruta a mano. Proteus escribe un nuevo mod de Penumbra y lo abre.

Las ranuras de textura que el material elegido no puede usar aparecen atenuadas.

Un objetivo de piel de cuerpo cubre también el mismo cuerpo en todas las demás razas que comparten su disposición de texturas, así que el mod te sigue si cambias de raza. La pestaña muestra cuántos materiales suma eso. Los cuerpos de mujer comparten una disposición y los de hombre otra; los Lalafell y los Hrothgar masculinos tienen la suya propia y no se incluyen.

#### Importar

Toma un paquete de mod y lo convierte en un mod de Proteus. Se admiten cinco tipos:

**Mods normales de Penumbra (`.pmp`)** — lleva partes de un mod de equipo corriente sin ocupar una ranura, y consigue además las funciones avanzadas de tabla de colores. Para convertir un mod que ya tengas instalado en Penumbra, elige el `meta.json` de su carpeta en lugar de un archivo de paquete. Los paquetes en el formato antiguo de Penumbra los actualiza primero Penumbra y luego se convierten.

Sigue siendo un mod de Penumbra corriente: Penumbra sigue decidiendo si está activo y qué opciones están seleccionadas. Lo que cambia es que sus piezas se dibujan sobre el objeto portador de Proteus en lugar de sobre una ranura de equipo real, así que tu glamour queda intacto.

El efecto secundario útil es que **puedes llevar varias de sus opciones a la vez**. Normalmente, dos opciones del mismo grupo reclaman la misma ruta de modelo y el juego solo puede mostrar una, así que un paquete no puede ofrecer físicamente «esta pieza *y* aquella». Tras importarlo, cada pieza seleccionada se añade por separado.

- Las piezas llegan **desactivadas**. Marca después en Penumbra las que quieras; hasta entonces no se lleva nada puesto.
- Un paquete que *ya* es un mod de Proteus se instala exactamente como lo construyó su autor. No se convierte nada.
- La piel se elimina durante la importación. Esto es ideal para accesorios como joyas, piercings y chaquetas. Si importas una camisa, solo encajará si tu ranura de torso equipada es de la misma talla.

**Paquetes de superposición de Onion (`.omp`)** — lleva sus capas como superposiciones de Proteus que puedes recolorear, reordenar, hacer brillar, etc.

Un paquete que incluye el mismo arte en varias disposiciones UV (bibo, gen3, vanilla) se convierte en un grupo de selección única **Body UV** en Penumbra, preajustado a la disposición que corresponde al cuerpo que llevas, de modo que solo se compone una a la vez. La opacidad de una capa va horneada en la imagen; una capa con un modo de fusión distinto de Normal se omite y se indica, porque Proteus solo compone alpha-over. Los grupos de opciones y los filtros de raza propios de Onion no se importan.

**Tatuajes luminosos de Atramentum Luminis (`.ttmp2`)** — lleva el brillo como una superposición de Proteus que puedes recolorear y atenuar, sin ningún mod de shader.

Los paquetes de Atramentum Luminis esconden su brillo en el canal alfa de una textura, y sin ese mod de shader instalado no representan absolutamente nada. Proteus extrae el brillo y lo reconstruye como una superposición normal: los paneles que el artista marcó se convierten en una segunda piel, y el propio arte alimenta un material de brillo animado, así que el neón conserva sus colores píxel a píxel. El control **Brillo** en Colores hace entonces lo que esperas, y puedes vincular todo el conjunto a un diseño como cualquier otra superposición.

- La textura de cuerpo del paquete también entra, como una opción aparte llamada **Piel del autor**, activada por defecto: lleva las partes del tatuaje que no brillan, y conserva tu propio tono de piel en lugar del del autor. Desmárcala en Penumbra si solo quieres el brillo.
- Proteus reconoce bibo y gen3 directamente. Para cualquier otro cuerpo, pinta sobre el que llevas puesto sin redimensionar, y lo indica; el selector **Cuerpo** lo sobrescribe si el paquete se hizo para otra cosa.
- No hay filtro de raza ni de sexo, así que el mod pinta cualquier personaje que tenga un cuerpo con el mismo material. Desactívalo en Penumbra para los personajes para los que no fue pintado.
- El brillo de ojos de un paquete no se importa. Para tener ojos que brillen, importa un paquete de texturas de ojos (más abajo).

**Paquetes de piel emisiva (`.pmp`)** — arte de brillo hecho para un shader de piel sustituido, llevado como una superposición de Proteus que puedes recolorear y atenuar, sin ningún mod de shader.

Un `.pmp` que solo contiene arte de brillo y ningún modelo se lee como un paquete de piel emisiva en lugar de como un mod normal. Proteus lee el brillo del canal alfa de cada textura y lo pinta sobre la piel que ya llevas; los materiales de cuerpo propios del paquete se quedan fuera, porque solo funcionan con el shader sustituido.

- Proteus reconoce bibo y gen3 directamente. Para cualquier otro cuerpo, pinta sobre el que llevas puesto sin redimensionar, y lo indica; el selector **Cuerpo** lo sobrescribe si el paquete se hizo para otra cosa.
- Si Proteus no sabe para qué cuerpo se pintó una textura y tu personaje aún no se ha dibujado, esa textura se omite: entra en el juego y vuelve a abrir el paquete.
- Como con los paquetes de Atramentum Luminis, no hay filtro de raza ni de sexo: desactiva el mod en Penumbra para los personajes para los que no fue pintado.

**Paquetes de texturas de ojos (`.zip`)** — ojos con un brillo que se mueve.

Elige un `.zip` de imágenes de ojos sueltas cuyos nombres terminen en base, mask o norm. Los ojos entran como texturas normales, y la forma que marca el canal rojo de la máscara recibe un brillo animado que puedes recolorear o atenuar en Colores.

- El brillo se recorta para la cara que llevas al importarlo, sobre el iris de esa cara en todas las razas, así que te sigue si cambias de raza. Si tu personaje aún no se ha dibujado, se recorta para la primera cara del juego. Para llevarlo con otra cara, vuelve a importar el paquete mientras llevas esa cara.
- **Forma del brillo** elige cuánto de la máscara brilla: **Ilustración y su degradado**, la opción por defecto, conserva el suave desvanecimiento alrededor de la ilustración, y **Solo la ilustración** mantiene el brillo dentro de ella. Se hornea al importar, así que elígelo antes de importar.
- Un paquete sin máscara, o con una máscara que no marca nada, importa igualmente sus ojos, solo que sin el brillo.


**Preajustes (`.ptp`)** — un aspecto que alguien compartió para un mod que ya tienes.

Un preajuste no es un mod, así que no se instala nada: Proteus lee para qué mod se hizo, se ofrece a añadirlo a ese, y lo dice si no lo tienes con ese nombre — entonces eliges tú el mod correcto. Se guarda, no se pone; llévalo desde la sección Preajustes de ese mod en Color cuando quieras.

Los paquetes de Onion, de Atramentum Luminis y de piel emisiva también ofrecen **Convertir las capas a .tex BC7**, desactivado por defecto. Guarda el arte importado comprimido por bloques: cerca de un cuarto del tamaño en disco, y ningún PNG que decodificar cada vez que Proteus compone. La compresión por bloques tiene pérdidas, así que déjalo desactivado para conservar las imágenes del paquete exactamente como las hizo su autor. Aparece atenuado cuando el compresor de Proteus no está cargado.

#### Exportar

Guarda uno de tus mods de Proteus como paquete de mod de Penumbra (`.pmp`) para compartirlo. Elige el mod en la lista desplegable, pulsa **Exportar** y elige dónde ponerlo: el nombre de archivo se rellena a partir del nombre del mod, y el diálogo se abre en tu escritorio la primera vez y después donde guardaste la última vez.

El paquete es una copia directa de la carpeta del mod, así que no se pierde nada: opciones, tablas de colores, máscaras, efectos de brillo y capas de equipo vienen todos, y el Proteus de quien lo reciba los detecta en cuanto Penumbra los instale. También se pueden exportar mods desactivados.

#### Ajustes

| Ajuste | Qué hace |
|---------|-------------|
| Activado | Interruptor maestro. Al apagarlo, Proteus borra su salida, te redibuja sin ella, desactiva el mod «Proteus» gestionado en Penumbra y detiene los vínculos de diseño. Todas las funciones de Proteus se retiran. |
| Redibujado automático | Deja que Proteus se mantenga al día por su cuenta: recompone tras cambiar de zona, cambiar de equipo y los redibujados, y luego recarga tu personaje para que veas el resultado. Al apagarlo, Proteus pasa a ser casi del todo manual. Tu aspecto se mantiene, pero una edición no se verá hasta que algo te redibuje. |
| Subir prioridad del mod automáticamente | Cuando se confirma que otro mod está sobrescribiendo una textura de piel en la que Proteus compone, sube la prioridad de Proteus en Penumbra por encima de ese mod y lo indica en el chat. |
| Recarga in situ | Refresca las texturas a través de Glamourer en lugar de un redibujado completo, evitando el parpadeo de desaparecer y reaparecer. Activado por defecto. |
| Ponerme lo que elija en el Estudio | Elegir un modelo en la lista del Estudio también se lo pone a tu personaje. Desactivado, elegir solo lo abre. Activado por defecto. |
| Activar compresión | Comprime por bloques las texturas horneadas, reduciéndolas a cerca de un cuarto de su tamaño en disco y en VRAM. Desactivado por defecto: es lo más lento que hace Proteus, y en un PC antiguo puede retener tu look un minuto o más por cada cambio. Actívalo solo si vas justo de memoria de vídeo. En un PC demasiado lento para ella, Proteus deja las texturas sin comprimir aunque esté marcada, y te dice por qué. |
| Alfa nítido | Experimental. Mantiene funcionando las sphere maps y la metalicidad en pose de grupo, a cambio de bordes más duros en las telas transparentes. |
| Caché de texturas (MB) | Cuántos datos de textura decodificados mantener en memoria entre composiciones. |
| Ocultar mallas de cuerpo redundantes | Omite la piel que la segunda piel dibujaría dos veces: anillos de refuerzo de articulaciones que la parte vecina ya cubre, y copias sobrantes de una región. Activado por defecto, seguro en cualquier cuerpo. |
| Alojar en gafas invisibles | Deja que la segunda piel viaje en la ranura de accesorio facial para que tus anillos sigan libres. |
| Atenuación del tono de piel | Con cuánta fuerza resisten las superposiciones ser teñidas por tu tono de piel. |
| Oclusión ambiental / Suavidad de la sombra / Skindenting | Intensidad global de la sombra de contacto y de la hendidura de normales alrededor de los bordes de las correas. |
| Reaccionar a la luz de la escena | Deja que las filas de color marcadas con **Se desvanece con luz** se atenúen a medida que aumenta la luz sobre ti. Al apagarlo, todos los brillos arden a pleno en todas partes. |
| Fijar el nivel de luz a mano / Nivel de luz | Ignora la escena y usa el deslizador en su lugar. Es la forma más rápida de ver un brillo solo nocturno sin esperar al anochecer, y el ajuste adecuado para la pose de grupo. |
| Resplandor de fondo | El suave resplandor de brasas que flota detrás de la ventana. Activado por defecto. |
| Reducir el movimiento | Mantiene la ventana quieta: los efectos al pasar el ratón se aplican de golpe, y el resplandor de fondo y el pulso de los mods activos dejan de moverse. |

Cinco botones de aquí merecen mención:

- **Copiar registros** — hace un refresco completo y guarda un zip en tu escritorio: todo lo que Proteus registra mientras tanto y lo que registró en la hora anterior; tus ajustes, vinculaciones y mods activados, con sus opciones; y una captura de pantalla del juego sin su interfaz. De los dos archivos de texto se quitan tu nombre de usuario de Windows, el nombre de tu personaje y los nombres de tus colecciones de Penumbra. La imagen queda tal cual: mírala antes de publicarla, porque puede mostrar a tu propio personaje y a otros jugadores. Adjunta el zip cuando informes de un problema.
- **Restaurar accesorio modificado** — fuerza un redibujado completo si alguna vez una segunda piel se queda atascada en un anillo o una pulsera tras desactivarla o cambiarla.
- **Vaciar caché de texturas** — úsalo cuando una edición de textura no aparece, por ejemplo si has vuelto a exportar una superposición con el mismo tamaño.
- **Texturas de efecto de brillo** — abre la carpeta de la que Proteus lee los mapas de desplazamiento del brillo animado. Deja imágenes ahí y aparecerán en la lista Efecto de cada superposición de equipo. Pasa el ratón por el botón para ver la ruta completa.
- **Imágenes de matcap** — abre la carpeta donde viven tus propias imágenes de matcap, `Penumbra/Proteus/Matcaps`. Las imágenes que pongas ahí aparecen en **Tus imágenes** en la herramienta Matcaps del Estudio.

En **Diagnóstico**, dos listas muestran lo que hizo la última composición. **Piel base** nombra el mod del que se lee cada textura de piel; pasa el ratón por una línea para ver su ruta del juego. Un mod marcado *(sin confirmar)* aún no está confirmado como dueño, y si una línea nombra el mod equivocado, **Vaciar caché de texturas** vuelve a averiguarlo. **Alcance de superposiciones** muestra, para cada material, cuántas superposiciones llegaron a su difusa, sus normales y su máscara: una línea en rojo es un material al que una superposición debía llegar y no llegó, y *solo efectos* significa que solo lo tocaron la oclusión ambiental o la supresión del tinte de piel. Una captura de pantalla de ambas listas ayuda cuando informas de una textura que no aparece.

##### Pelo

La sección **Pelo** adapta los mods de pelo a ti: lleva el pelo hecho para otra raza a la cabeza de tu raza, hace que el pelo quepa bajo los sombreros, y puede quitar las orejas de gato al pelo de miqo'te. Igual que el Estudio, cada una escribe en el propio mod de pelo, así que sigue funcionando con Proteus apagado y viaja con el mod si lo exportas.

**Pelo hecho para otra raza.** Muchos mods de pelo están hechos para una sola raza, así que en cualquier otra raza el juego muestra su propio peinado en su lugar. Con **Adaptar los mods de pelo hechos para otra raza** activado, Proteus adapta el peinado del mod a la cabeza de tu raza y lo añade a la misma opción del mismo mod, de modo que sigue los propios interruptores de ese mod.

- Revisa los mods de pelo activados en tu colección una vez después de actualizar, al activar el ajuste, al pulsar **Comprobar ahora** y cada vez que se instala, se activa o se cambia un mod de pelo. El peinado que te pones también se adapta. El chat indica los números de los peinados adaptados, para que sepas cuál elegir; Glamourer muestra el número.
- La sección muestra la comprobación mientras avanza, con **Cancelar**, y lista cada peinado que adaptó. Cada uno tiene su propio **Deshacer** (mantén Ctrl o Mayús y haz clic), y **Deshacer todo lo que ajustó esta comprobación** los revierte todos (haz clic dos veces). Un peinado deshecho no vuelve a adaptarse por sí solo.
- Solo para tu propia raza, desde razas del mismo sexo. Una raza que solo te estás probando no se adapta: Proteus espera a que la hayas mantenido 30 segundos.
- El pelo con físicas conserva sus físicas. Cuando al esqueleto de tu raza le faltan los huesos con los que se mueve un peinado, la adaptación trae consigo el esqueleto y las físicas de la raza de origen para ese peinado.
- Un peinado que no quedaría bien en tu cabeza (se hunde en ella o se separa de ella) se ajusta igualmente, y Proteus dice cuál, para que lo revises en el juego.
- Un peinado que el doblado deja en parte del revés se ajusta igualmente, y Proteus dice cuál, para que lo revises en el juego.
- Las cabezas difieren en forma, no solo en tamaño, así que al doblar un peinado sobre una cabeza más grande parte de él puede hundirse en la nuca y dejar ver una calva. Proteus vuelve a sacar ese pelo hasta donde estaba en la cabeza original, y no más allá. En una cabeza mucho más grande (Hrothgar) el pelo se estira un poco para cubrirla. Si algo sigue hundiéndose, Proteus te lo dice. El pelo que Proteus adaptó antes de esta actualización se vuelve a adaptar la próxima vez que lo lleves, o desde el Estudio.
- Para cubrir todas las razas a la vez, abre un modelo de pelo en el **Estudio** y usa **Portar a todas las razas**. En **También para el otro sexo** también puedes marcar razas del otro sexo: llevarán entonces este peinado en lugar del estilo del juego con ese número. Proteus mantiene al día esos portados, pero nunca crea uno por sí solo. Cada raza del otro sexo se puede portar por separado: su peinado portado recibe su propia copia del material, así que las demás razas conservan el peinado del juego. Si el pelo no tiene orejas propias, una raza miqo'te tiene una segunda línea, **Miqo'te con orejas**: el mismo portado más las orejas del peinado del juego con ese número, con el material del propio juego. Marca las dos líneas, o añade la segunda más tarde, y el mod tendrá en Penumbra una opción para mostrar u ocultar las orejas, **Miqo'te ears**. Portar solo añade: para volver a una sola forma, usa **Quitar versiones portadas** y porta la línea que quieras. Después la opción se queda en el mod, sin efecto. Necesita el ajuste **Enable Custom Shape and Attribute Support** de Penumbra, activado por defecto. Si dos mods activados tienen esta opción para la misma raza y el mismo peinado, decide el de mayor prioridad; un mod portado solo con orejas también las pierde con el **Off** de otro mod.
- Una adaptación que cambies en el Estudio (el pincel, los interruptores de partes o un matcap) se queda como está: Proteus no la rehace ni la deshace, ni rehace por sí solo las adaptaciones de otras razas que comparten su material, hasta que deshagas ese cambio. Adaptar a mano una de esas razas sigue rehaciéndola.

**Orejas de miqo'te.** Muchos mods de pelo para miqo'te modelan las orejas de gato dentro del peinado. Con **Quitar las orejas a los mods de pelo de miqo'te** marcado (desactivado por defecto), Proteus hace una copia sin orejas del peinado que llevas como miqo'te y apunta la opción del mod a esa copia.

- Los archivos propios del autor nunca se cambian: las copias van en una carpeta `Proteus Earless` dentro del mod.
- Cambia el propio mod, así que todo personaje dibujado con ese mod activado —en todas las colecciones, y cualquiera con quien lo compartas— se queda sin orejas con él. El chat avisa cuando ocurre.
- Si el mod ya tiene una opción propia sin orejas, la sección la nombra, para que puedas elegirla en Penumbra en su lugar.
- Al desactivarlo, las orejas vuelven a todos los mods que Proteus cambió.
- Funciona con o sin **Adaptar los mods de pelo hechos para otra raza**.

**Sombreros.** La mayoría del pelo con mods no tiene soporte para sombreros, así que un sombrero puesto encima lo atraviesa. Proteus aplasta contra tu cabeza el pelo que cubriría un sombrero.

- **Adaptar los peinados a los sombreros** está activado por defecto. Proteus espera a que lleves un sombrero de verdad, entonces adapta el peinado debajo y te lo dice en el chat. Si nunca llevas sombrero, tus mods de pelo no se tocan nunca. Desmárcalo para detenerlo, y tu elección se mantiene.
- **Ocultar las coletas** hace además que desaparezcan, mientras llevas un sombrero, las partes que ningún sombrero podría cubrir: coletas, coletas laterales, una caída larga por la espalda. Desactivado por defecto, porque ocultar es todo o nada y una parte mal juzgada sencillamente desaparece.
- O adapta tú mismo el peinado que llevas puesto. La sección dice cuántos puntos se aplastarían y cuánto, y **Adaptar** escribe el cambio.
- **Deshacer** (mantén Ctrl o Mayús y haz clic) devuelve el peinado que llevas puesto. Un mod de pelo suele traer un modelo por raza, así que **Deshacer los peinados de este mod** devuelve todos los peinados que Proteus cambió en ese mod. Los originales se guardan en `Proteus/hatcompat-backup/` dentro del mod.
- El pelo cuyo autor ya añadió soporte para sombreros se deja en paz, y el pelo que viene con el juego ya funciona. La excepción es un soporte para sombreros que oculta mucho más pelo del que cubre un sombrero, normalmente heredado del peinado a partir del cual se construyó. Proteus se ofrece a medirlo de nuevo y reemplazarlo.
- **Reemplazar el soporte para sombreros que trae un peinado** hace que Proteus descarte el ajuste a sombreros hecho a mano por el autor y use el suyo propio. Desactivado por defecto, ya que un ajuste hecho a mano suele ser mejor. La versión del autor se conserva y vuelve cuando lo desactivas.
- Algunos peinados están soldados en piezas demasiado grandes para que el formato de formas del juego pueda abarcarlas. Esos puntos conservan su forma, así que un sombrero puede seguir atravesándolos ahí.

##### Ajuste al cuerpo

Ajusta por sí solo el equipo de torso, piernas, manos y pies a tu cuerpo, en cuanto te lo pones. Proteus averigua para qué mod de cuerpo y talla se hizo el equipo, lo reajusta a tu cuerpo igual que la herramienta [Talla de cuerpo](#talla-de-cuerpo) del Estudio, guarda la talla nueva en el propio mod del equipo y la activa. El chat avisa cuando empieza y cuando termina.

1. Marca **Ajustar el equipo a mi cuerpo al ponérmelo**.
2. Elige una **Colección**. Cada colección de Penumbra tiene su propia elección, y empieza en la que estás usando ahora.
3. Para cada parte —pecho, piernas, manos y pies— elige un mod de **Cuerpo** y una **Talla**. El primer cuerpo que elijas se pone en todas las partes que tenga, con la talla que llevas en él (o, si no, su primera talla). Las manos y los pies siguen la talla del pecho o de las piernas salvo que elijas una. Cada parte conserva el cuerpo que elijas para ella, pero la ropa no se ajusta entre un cuerpo Rue y otro: solo en el lado de su propia parte. **Olvidar el cuerpo de esta colección** y una elección ponen un mismo cuerpo en todas las partes. Elige **Ninguno** en una parte cuya ropa deba quedarse como está.
4. El equipo que te pongas a partir de ahora se reajusta. Para lo que ya llevas puesto, pulsa **Ajustar lo que llevo puesto**.

Conviene saber:

- **Ajustar también el equipo original del juego** reajusta además las piezas vanilla. No tienen un mod en el que guardarse, así que cada una recibe un mod nuevo propio, con el nombre del objeto y del cuerpo, dentro de **Ampliaciones de Proteus**.
- **Añadir los piercings de mi cuerpo al equipo ajustado** desactivado por defecto, añade los piercings de tu mod de cuerpo al equipo ajustado. Las uñas siempre se incluyen. El equipo ya ajustado conserva lo que tenía: deshaz y vuelve a ajustar lo que llevas puesto para cambiarlo.
- **Conservar el vello púbico de mi cuerpo en el equipo reajustado** desactivado por defecto, trae el vello púbico de tu mod de cuerpo al equipo reajustado, donde el equipo muestra esa piel y ninguna tela la cubre. El equipo ya reajustado conserva aquello con lo que se hizo.
- **Tus elecciones en Penumbra mandan.** Si eliges tú mismo la opción **Original** de un mod u otra talla, Proteus lo deja en paz. Si un mod ya tiene tu talla, sea del autor o creada en el Estudio, se activa esa opción en lugar de crear una nueva.
- Si Proteus no sabe para qué cuerpo se hizo una pieza, o la pieza no tiene piel de cuerpo que leer, la deja como está y lo dice en el chat. Aún puedes reajustarla a mano en el Estudio.
- **Deshacer el ajuste de lo que llevo puesto** (mantén Ctrl o Mayús y haz clic) quita las tallas que el ajuste automático creó para el equipo que llevas, borra los mods que creó para el equipo vanilla y devuelve las opciones que tenías antes. Esas piezas no se volverán a reajustar salvo que pulses **Ajustar lo que llevo puesto**. Las tallas que hiciste tú en el Estudio se quedan.
- **Ajustado automáticamente, lo que llevas ahora** muestra las piezas ajustadas que llevas, cada una con su propio **Deshacer** (mantén Ctrl o Mayús y haz clic), para que una vuelva atrás y las demás conserven su talla. Las piezas cuya talla da la misma opción vuelven juntas, y la descripción las nombra.
- **Olvidar el cuerpo de esta colección** lo desactiva para esa colección.

##### Sombreadores del equipo

El equipo hecho antes de Dawntrail aún usa el sombreador antiguo del juego (`characterlegacy.shpk`). Con **Actualizar el equipo antiguo a los sombreadores de Dawntrail** marcado, Proteus reescribe al sombreador de Dawntrail (`character.shpk`) los materiales con el sombreador antiguo de los mods que te pongas, dentro del mod y guardando antes una copia de cada archivo en `Proteus/shaderupgrade-backup/`. Está desactivado por defecto. Igual que con el Estudio, el cambio está en los propios archivos del mod, así que sigue funcionando con Proteus apagado y viaja con el mod si lo exportas.

- La sección cuenta lo que se actualizó y lo que se quedó con el sombreador antiguo. Pasa el ratón por la cuenta para ver por qué se quedaron piezas con el sombreador antiguo y cuántas por cada motivo.
- **Actualizar lo que llevo puesto** actualiza lo que llevas, incluidas las piezas que deshiciste antes.
- **Deshacer en lo que llevo puesto** (mantén Ctrl o Mayús y haz clic) devuelve los archivos del autor y deja esas piezas en paz hasta que las vuelvas a actualizar. Una actualización que el autor haya publicado desde entonces se conserva. Un archivo editado después de actualizarlo se queda como está, y su original sigue en la carpeta de copias.
- Desactivarlo detiene las siguientes actualizaciones, pero no las deshace.

##### Variantes del equipo

Muchos mods de equipo sustituyen el modelo de una pieza pero solo traen su material para una variante, así que al llevar la pieza en otra variante el modelo del mod muestra el material del juego, el de otro conjunto o ninguno. **Apuntar todas las variantes del equipo puesto al material de su mod**, activado por defecto, lo arregla al ponerte la pieza: Proteus copia las rutas de material del mod a las carpetas de las demás variantes, dentro de las propias opciones del mod, como «Apply to All Variants» de TexTools pero solo para el material. Las partes, los VFX y el sonido siguen siendo los suyos. El cambio sigue funcionando con Proteus apagado y viaja con el mod si lo exportas.

- La sección cuenta las piezas reapuntadas y las que se dejaron. Pasa el ratón por la cuenta para ver cuáles y por qué se dejó una pieza: por ejemplo, el mod trae varias variantes propias, fija él mismo la variante o su material viene de otro mod.
- **Reapuntar lo que llevo puesto** reapunta lo que llevas, incluidas las piezas que deshiciste antes.
- **Deshacer en lo que llevo puesto** (mantén Ctrl o Mayús y haz clic) quita las entradas de Proteus y deja esas piezas en paz hasta que las vuelvas a reapuntar. Una entrada que alguien haya cambiado desde entonces se conserva.
- Desactivarlo detiene los siguientes cambios, pero no los deshace.

##### Collares y brazaletes

El juego oculta tu collar o tus brazaletes con algunas prendas de torso, y un mod para una de ellas suele mantenerlo aunque su propio modelo deje sitio. **Mostrar collares y brazaletes con las prendas de torso puestas**, activado por defecto, corrige el mod al ponerte la prenda para que se vean. El cambio sigue funcionando con Proteus apagado y viaja con el mod si lo exportas.

- Si el autor los ocultó a propósito, se deja como está, igual que las prendas del propio juego, los guantes y los sombreros. Pasa el ratón por la cuenta para ver por qué algo sigue oculto.
- Proteus nunca redibuja tu personaje por su cuenta para esto. Si un collar o brazalete no aparece enseguida, lo hará en el próximo redibujado, o al quitártelo y volver a ponértelo.
- **Mostrar con lo que llevo puesto ahora** vuelve a examinar tu prenda de torso, aunque la hubieras deshecho, y te redibuja si algo debería aparecer.
- **Deshacer lo que llevo puesto** (mantén Ctrl o Mayús y haz clic) deja la prenda como estaba y no la toca hasta que la vuelvas a mostrar. Una entrada que alguien haya cambiado desde entonces se conserva.
- Desactivarlo detiene los siguientes cambios, pero no los deshace.

### Preajustes

Un **preajuste** es un aspecto con nombre para **un solo mod**: qué opciones tiene marcadas, todos sus colores y su brillo y ajustes de capa. Los paquetes complejos — monos, medias — traen una docena de grupos, y dar con una combinación que merezca la pena significa toquetear casillas hasta que algo encaje. Un preajuste conserva esa combinación.

Los preajustes están en una sección plegable **Preajustes** al final del editor de color de un mod, debajo de Avanzado. **+ Guardar…** conserva con un nombre el aspecto actual del mod; la lista desplegable de al lado elige cuál se lleva puesto. Plegada, la cabecera sigue diciendo cuál llevas.

- Los preajustes marcados con `*` vinieron con el mod. Son de solo lectura: al editar uno obtienes tu propia copia, así que una actualización del mod nunca puede sobrescribir lo que guardaste.
- Un `●` junto al preajuste puesto significa que has cambiado algo desde que se guardó. **Actualizar** incorpora esos cambios; si lo ignoras, el preajuste se queda como estaba.
- **Sin preajuste** devuelve los colores propios del mod. Tus opciones marcadas se quedan como están: quitar un aspecto no es pedir deshacer tus propios cambios.
- Probar preajustes es gratis. Solo las opciones marcadas se escriben en Penumbra; los colores y ajustes de capa van por encima mientras se lleva un preajuste, y los archivos del mod nunca se tocan.

Comparte uno con **Copiar código** (una cadena para pegar en el chat) o **Exportar…** (un archivo `.ptp`). Al otro lado se usa **Pegar código** o **Importar…**; un preajuste hecho para otro mod lo advierte antes de añadirse.

Aplicar un preajuste con un vínculo de diseño activo hace vista previa sobre ese vínculo, como cualquier otra edición: pulsa **Actualizar** en la pestaña Vínculos para conservarlo. Aplicar un diseño de Glamourer quita los preajustes puestos, ya que el diseño lleva sus propios colores; los preajustes en sí siguen guardados.

Si una actualización del mod renombra o quita una opción, aplicar un preajuste antiguo pone todo lo que aún existe y te dice qué no pudo.

### Editor de colores

Haz clic en **Colores** junto a un mod para abrir su editor de colores en su propia ventana. Permite teñir superposiciones, controlar el brillo y ajustar propiedades de material por región sin editar ningún archivo.

Cada opción de superposición activa tiene su propia pestaña arriba, ordenadas según cómo se apilan. Arrastra una pestaña para reordenarlas. Si el mod usa máscaras, se fija arriba una pestaña **Máscaras**: las máscaras siempre se representan por encima de todo lo demás.

#### Modo de representación

Proteus deduce cómo debe representarse cada superposición a partir de las funciones que realmente usas, y muestra el resultado como una insignia **Se representa como**:

- **Skin (pintado)** — compuesto en tu piel. El valor por defecto.
- **Cloth** — una segunda piel que usa sphere maps, metalicidad o especular.
- **Brillo animado** — una segunda piel con un efecto de brillo desplazable.

No tienes que elegir: poner una sphere map ya lo convierte en Cloth por sí solo. Si necesitas forzarlo, abre **Avanzado** y fija un modo. **Restaurar valores predeterminados** devuelve ahí los ajustes que el mod trae de fábrica.

#### Avanzado

Bajo las filas, **Avanzado** guarda los ajustes que se aplican a todo el mod en lugar de a una sola fila:

| Ajuste | Qué hace |
|---------|-------------|
| Forzar modo de representación | Fija Skin / Cloth / Brillo animado en vez de dejar que decidan las funciones. **Volver a automático** lo libera. |
| Superponer en gen2/vanilla | Pinta este mod también sobre la piel vanilla (gen2) que lleves puesta, normalmente la piel que viene con una pieza de equipo. Activado por defecto, y no cuesta nada cuando no llevas piel vanilla encima. bibo y gen3/Eve se pintan siempre. Se aplica a todo el mod y es un ajuste global: los vínculos de diseño no lo capturan. |
| Superponer en hombres | Pinta también el arte femenino de este mod en hombres (TBSE o el cuerpo masculino vanilla), trasladado a su propia distribución mediante los mapas de cuerpo masculino, que se descargan la primera vez que hacen falta; hasta entonces no se pinta nada sobre él. El arte hecho para hombres nunca se modifica. Activado por defecto; se aplica a todo el mod y es un ajuste global: los vínculos de diseño no lo capturan. |
| Restaurar valores predeterminados | Devuelve los colores, el brillo y el modo de esta opción a los ajustes que Proteus registró por primera vez para el mod. Mantén Ctrl para armarlo. |

Si un mod no tiene ninguna opción activa no hay colores que mostrar, pero **Avanzado** sigue apareciendo para que **Superponer en gen2/vanilla** siga estando a mano.

#### Efectos y Geometría

Otras dos secciones plegables se aplican a todo el mod:

- **Efectos** contiene el selector de efecto de brillo animado y **Skindent**, la sombra de contacto y la hendidura de normales en los bordes de las correas. Skindent está apagado salvo que el paquete lo pida, porque trata la cobertura como tela apretada contra la piel, lo cual es falso para un tatuaje. **Paquete** sigue lo que pidió el mod; **Sí** y **No** lo sobrescriben.
- **Geometría** remodela la prenda que Proteus construye a partir de tu cuerpo, para que se lea como tela y no como pintura. Proteus construye una segunda piel copiando tu cuerpo, así que por defecto sigue cada hueco:
  - **Tender sobre el escote**: la tela entre los pechos pasa recta por encima, como hace la tela de verdad. Nada se tira hacia dentro, así que no puede clavarse en el cuerpo.
  - **Tender sobre los glúteos**: lo mismo a lo ancho del asiento.
  - **Tensar la tela sobre el ombligo**: la tela queda plana sobre el ombligo en lugar de hundirse en él.
  - **Suavizar entre las piernas**: suaviza el pliegue de la entrepierna. Esto cambia el cuerpo de debajo, así que se aplica a todas las prendas que lleves a la vez.
  - **Suavizar el pezón**: suaviza la tela por encima. Aún sin terminar: el cuerpo de debajo conserva su forma, así que en una prenda ajustada todavía puede marcarse.
  - **Cubrir los dedos de los pies**: cubre los dedos con una sola puntera redondeada, como sientan las medias y los calcetines, en vez de seguir cada dedo. En un mod que incluye su propia puntera, es la opción *Toe Cap* del mod en Penumbra (en su grupo Masks, si permite varias elecciones): se guarda en tu colección de Penumbra, y un diseño de Glamourer que incluya el mod la conserva. En cualquier otro mod, incluido uno cuyo Toe Cap está en un grupo de una sola elección (selecciónalo en Penumbra para la puntera del autor), Proteus pone la puntera por su cuenta y el ajuste se guarda en los ajustes de Proteus del mod: se aplica en todas las colecciones y va con el mod cuando lo exportas, pero los diseños y los preajustes no lo capturan. Marcarlo convierte las capas de piel del mod en una segunda piel para que la puntera tenga algo que moldear. La puntera está hecha para Bibo+, Neolithe, Rue y YAB; en otros cuerpos la prenda se construye, pero los dedos se quedan como están.

  Activar cualquiera de los cinco primeros hace que el mod se represente como segunda piel. **Cubrir los dedos de los pies** hace lo mismo con los overlays del cuerpo que no estén fijados en Piel ni sean un estampado; si nada del mod puede convertirse en una prenda sobre el cuerpo, la casilla lo indica.

#### Opciones de capa

Bajo las filas, la pestaña de una capa puede mostrar:

- **Esta capa es toda la piel** — para un mod de piel convertido, arte que *es* la piel en lugar de algo puesto encima. Su mapa de normales sustituye al de la piel en vez de sumarse a él, y la atenuación del tono de piel baja a 0 para que asome tu propio tono.
- **Este arte es asimétrico** — actívalo cuando los dos lados deban ser distintos: un tatuaje en un solo brazo, un maquillaje sin espejo. Un cuerpo y una cara vanilla pliegan el arte por la mitad, así que sin esto un lado se refleja sobre el otro. Proteus no puede detectarlo por ti.
- **Puntera reforzada** — en una media con puntera reforzada (**Cubrir los dedos de los pies** en Geometría), teje una puntera más densa: un panel más oscuro por el que los dedos siguen transparentándose, que se difumina en el borde. **Densidad** fija cuánto tapa. Se guarda en el mod, así que los preajustes y los diseños no lo capturan.

#### Filas

El editor muestra hasta 16 filas de tabla de colores. Las filas corresponden a regiones definidas por la textura de índice del mod (si tiene una). La fila 16 es el color de reserva que se usa cuando no hay textura de índice. Las filas que las texturas de índice seleccionan rara vez o nunca se ocultan; marca **Mostrar todas las filas** para volver a verlas, atenuadas.

Pulsa **Iluminar** en cualquier subfila para encender esa región en tu personaje y ver así qué fila controla qué. O simplemente apunta al botón de una fila (#01–#16): sus dos subfilas se iluminan en tu personaje mientras el puntero siga encima.

Cada fila tiene dos subfilas:
- **A** — se aplica donde el canal verde de la textura de índice vale 255.
- **B** — se aplica donde el canal verde vale 0. Los valores intermedios se mezclan de forma suave.

Para cada subfila:
- **Difusa** (muestra de color) — tinte multiplicativo aplicado a la superposición. El blanco (`#FFFFFF`) muestra los colores naturales de la superposición. Cualquier otro color la tiñe. Puedes recolorear una media gris lisa eligiendo un color aquí.
- **Brillo** (deslizador 0–1) — con cuánta fuerza brilla la superposición, con su propio color. La piel no puede brillar, así que ajustar esto cambia la superposición a una capa de tela, igual que hace una sphere map.
- **Opacidad** (deslizador de −100 a 100) — 0 es el valor por defecto del mod. −100 es transparente. 100 es totalmente opaco.
- **Sphere map / Metalicidad / Rugosidad / Especular** — disponibles en Cloth. Ajustar cualquiera de ellos cambia la superposición a una segunda piel.
- **Matcap** — disponible en Cloth: dibuja una matcap (la imagen de una esfera iluminada, ver [Matcaps](#matcaps)) bajo la parte de la superposición de esa subfila, para que una impresión pueda ir sobre metal brillante o cristal. Una subfila por superposición. Una imagen de tu biblioteca o del conjunto de Proteus se copia en `Proteus/Matcaps` del mod, así viaja con el mod. La nota de debajo indica, tras la siguiente actualización, cuánto de la fila cubre, o por qué no se dibuja. No cambia por sí sola la superposición a Cloth.

Las filas y subfilas se pueden copiar y pegar entre sí.

Los cambios se aplican en pantalla al instante y se recomponen alrededor de un segundo después de que dejes de editar. Se guardan en el `metadata.json` del mod, salvo que el vínculo de diseño activo haya capturado ese mod, en cuyo caso pertenecen a ese diseño hasta que pulses **Actualizar** en la pestaña Vínculos. Los cambios en mods que el vínculo no capturó se siguen guardando en su `metadata.json`.

### Agradecimientos
Muchísimas gracias a Sebby por enseñarme a usar el mapeo de imágenes basado en píxeles en lugar de hornear, y por publicar los mapas horneados bajo licencia MIT a través del loose texture compiler.

---
