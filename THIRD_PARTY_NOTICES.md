# Сторонние компоненты и благодарности (THIRD_PARTY_NOTICES)

RelayBox — это графическая оболочка, которая управляет замечательными
открытыми движками. Вся магия сетевого перехвата и обхода блокировок —
заслуга их авторов. Огромное им спасибо!

## ProxiFyre
- Автор: **Wiresock / Vadim Smirnov**
- Репозиторий: https://github.com/wiresock/proxifyre
- Лицензия: **AGPL-3.0** (https://github.com/wiresock/proxifyre/blob/master/LICENSE)
- Роль: движок проксирования отдельных приложений через SOCKS5
  (перехват пакетов драйвером, без TUN-адаптера).

## Windows Packet Filter / NDISAPI
- Автор: **Wiresock / Vadim Smirnov**
- Репозиторий: https://github.com/wiresock/ndisapi
- Лицензия: **MIT** (https://github.com/wiresock/ndisapi/blob/master/LICENSE)
- Роль: драйвер перехвата пакетов (ndisrd.sys), используется ProxiFyre и zapret.

## zapret
- Автор: **bol-van**
- Репозиторий: https://github.com/bol-van/zapret
- Лицензия: условия использования см. в репозитории автора.
- Роль: оригинальный движок обхода DPI (winws2).

## zapret-discord-youtube
- Автор: **Flowseal**
- Репозиторий: https://github.com/Flowseal/zapret-discord-youtube
- Лицензия: условия использования см. в репозитории автора.
- Роль: готовая сборка zapret для Windows со стратегиями обхода
  и служебными скриптами (service.bat, списки доменов и пр.).

## WPF-UI
- Автор: **lepoco**
- Репозиторий: https://github.com/lepoco/wpfui
- Лицензия: **MIT** (https://github.com/lepoco/wpfui/blob/main/LICENSE)
- Роль: библиотека современного интерфейса (Fluent Design) для WPF.

---

RelayBox не содержит бинарные файлы перечисленных проектов: они скачиваются
программой из официальных репозиториев авторов (GitHub Releases) при первом
запуске по нажатию кнопки в интерфейсе. Если вы распространяете RelayBox
вместе с этими бинарниками, учитывайте их лицензии (в частности, AGPL-3.0
у ProxiFyre).
