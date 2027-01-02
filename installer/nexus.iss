; Builds dist\NEXUS-Setup.exe. Called by build\build.ps1, which passes Version and Source.
#ifndef Version
  #define Version "1.2.0"
#endif
#ifndef FileVersion
  #define FileVersion Version
#endif
#ifndef Source
  #define Source "..\.artifacts\publish"
#endif

[Setup]
AppId={{8B1C6B5E-6A0D-4E57-9C1F-2F1B7C0E9A11}
AppName=NEXUS
AppVersion={#Version}
AppVerName=NEXUS {#Version}
AppPublisher=NEXUS
VersionInfoVersion={#FileVersion}
DefaultDirName={autopf}\NEXUS
DefaultGroupName=NEXUS
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.22000
PrivilegesRequired=admin
OutputDir=..\dist
OutputBaseFilename=NEXUS-Setup
#ifdef Sign
SignTool=nexus
SignedUninstaller=yes
#endif
SetupIconFile=..\src\Nexus.App\Assets\nexus.ico
UninstallDisplayIcon={app}\Nexus.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=force
RestartApplications=no
SetupLogging=yes
ShowLanguageDialog=auto

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ar"; MessagesFile: "compiler:Languages\Arabic.isl"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"
Name: "it"; MessagesFile: "compiler:Languages\Italian.isl"
Name: "nl"; MessagesFile: "compiler:Languages\Dutch.isl"
Name: "pl"; MessagesFile: "compiler:Languages\Polish.isl"
Name: "pt"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "tr"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "uk"; MessagesFile: "compiler:Languages\Ukrainian.isl"
Name: "ko"; MessagesFile: "compiler:Languages\Korean.isl"
Name: "ja"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "bg"; MessagesFile: "compiler:Languages\Bulgarian.isl"
Name: "ca"; MessagesFile: "compiler:Languages\Catalan.isl"
Name: "cs"; MessagesFile: "compiler:Languages\Czech.isl"
Name: "da"; MessagesFile: "compiler:Languages\Danish.isl"
Name: "fi"; MessagesFile: "compiler:Languages\Finnish.isl"
Name: "he"; MessagesFile: "compiler:Languages\Hebrew.isl"
Name: "hu"; MessagesFile: "compiler:Languages\Hungarian.isl"
Name: "hy"; MessagesFile: "compiler:Languages\Armenian.isl"
Name: "nb"; MessagesFile: "compiler:Languages\Norwegian.isl"
Name: "ptpt"; MessagesFile: "compiler:Languages\Portuguese.isl"
Name: "sk"; MessagesFile: "compiler:Languages\Slovak.isl"
Name: "sl"; MessagesFile: "compiler:Languages\Slovenian.isl"
Name: "sv"; MessagesFile: "compiler:Languages\Swedish.isl"
Name: "ta"; MessagesFile: "compiler:Languages\Tamil.isl"
Name: "th"; MessagesFile: "compiler:Languages\Thai.isl"

[CustomMessages]
en.Components=Network components:
ar.Components=مكونات الشبكة:
en.Driver=Allow NEXUS to install the signed WireGuard and Wintun network drivers when a tunnel starts (optional)
ar.Driver=السماح لـ NEXUS بتثبيت تعريفات الشبكة الموقّعة WireGuard وWintun عند تشغيل نفق (اختياري)
en.Startup=Start NEXUS with Windows (in the tray)
ar.Startup=تشغيل NEXUS مع Windows (بجوار الساعة)
en.ServiceFailed=The NEXUS service could not be started (code %1). Monitoring will not work until it runs. Details: C:\ProgramData\NEXUS\logs
ar.ServiceFailed=تعذّر تشغيل خدمة NEXUS (رمز %1). لن تعمل المراقبة حتى تعمل الخدمة. التفاصيل: C:\ProgramData\NEXUS\logs
en.Folder=Choose a folder inside “Program Files”. NEXUS runs with system rights, so its files must be in a place that only administrators can change.
ar.Folder=اختر مجلدًا داخل «Program Files». يعمل NEXUS بصلاحيات النظام، لذلك يجب أن تكون ملفاته في مكان لا يغيّره إلا المسؤول.
en.Info=NEXUS installs a Windows service that runs with system rights. It watches network connections, and changes network settings only when you turn on a feature.%n%nIt does not decrypt HTTPS, install certificates, or send usage data.%n%nUninstalling restores your original network settings.
ar.Info=يثبّت NEXUS خدمة Windows تعمل بصلاحيات النظام. تراقب الخدمة اتصالات الشبكة، ولا تغيّر إعدادات الشبكة إلا عند تشغيلك لميزة.%n%nلا يفك تشفير HTTPS ولا يثبّت شهادات ولا يرسل بيانات استخدام.%n%nإلغاء التثبيت يستعيد إعدادات الشبكة الأصلية.
en.InfoTitle=What will be installed
ar.InfoTitle=ما الذي سيُثبَّت
en.DeleteData=Also delete NEXUS settings, tunnel profiles and history?
ar.DeleteData=هل تريد أيضًا حذف إعدادات NEXUS وملفات الأنفاق والسجل؟
de.Components=Netzwerkkomponenten:
de.Driver=NEXUS darf die signierten Netzwerktreiber WireGuard und Wintun installieren, wenn ein Tunnel startet (optional)
de.Startup=NEXUS mit Windows starten (im Infobereich)
de.ServiceFailed=Der Dienst von NEXUS konnte nicht gestartet werden (Code %1). Ohne ihn funktioniert die Überwachung nicht. Details: C:\ProgramData\NEXUS\logs
de.Folder=Wählen Sie einen Ordner in „Program Files“. NEXUS läuft mit Systemrechten, deshalb müssen seine Dateien an einem Ort liegen, den nur Administratoren ändern können.
de.Info=NEXUS installiert einen Windows-Dienst, der mit Systemrechten läuft. Er beobachtet Netzwerkverbindungen und ändert Netzwerkeinstellungen nur, wenn Sie eine Funktion einschalten.%n%nEr entschlüsselt kein HTTPS, installiert keine Zertifikate und sendet keine Nutzungsdaten.%n%nDie Deinstallation stellt Ihre ursprünglichen Netzwerkeinstellungen wieder her.
de.InfoTitle=Was installiert wird
de.DeleteData=Auch Einstellungen, Tunnelprofile und Verlauf von NEXUS löschen?
es.Components=Componentes de red:
es.Driver=Permitir que NEXUS instale los controladores de red firmados WireGuard y Wintun cuando se inicie un túnel (opcional)
es.Startup=Iniciar NEXUS con Windows (junto al reloj)
es.ServiceFailed=No se pudo iniciar el servicio de NEXUS (código %1). La supervisión no funcionará hasta que se ejecute. Detalles: C:\ProgramData\NEXUS\logs
es.Folder=Elige una carpeta dentro de «Program Files». NEXUS se ejecuta con derechos del sistema, así que sus archivos deben estar en un lugar que solo los administradores puedan cambiar.
es.Info=NEXUS instala un servicio de Windows que se ejecuta con derechos del sistema. Observa las conexiones de red y solo cambia la configuración de red cuando activas una función.%n%nNo descifra HTTPS, no instala certificados y no envía datos de uso.%n%nAl desinstalarlo se restaura tu configuración de red original.
es.InfoTitle=Qué se va a instalar
es.DeleteData=¿Eliminar también la configuración, los perfiles de túnel y el historial de NEXUS?
fr.Components=Composants réseau :
fr.Driver=Autoriser NEXUS à installer les pilotes réseau signés WireGuard et Wintun au démarrage d’un tunnel (facultatif)
fr.Startup=Démarrer NEXUS avec Windows (près de l’horloge)
fr.ServiceFailed=Le service de NEXUS n’a pas pu démarrer (code %1). La surveillance ne fonctionnera pas sans lui. Détails : C:\ProgramData\NEXUS\logs
fr.Folder=Choisissez un dossier dans « Program Files ». NEXUS s’exécute avec les droits du système : ses fichiers doivent se trouver à un endroit que seuls les administrateurs peuvent modifier.
fr.Info=NEXUS installe un service Windows qui s’exécute avec les droits du système. Il observe les connexions réseau et ne modifie les paramètres réseau que lorsque vous activez une fonction.%n%nIl ne déchiffre pas HTTPS, n’installe pas de certificats et n’envoie pas de données d’utilisation.%n%nLa désinstallation rétablit vos paramètres réseau d’origine.
fr.InfoTitle=Ce qui sera installé
fr.DeleteData=Supprimer aussi les paramètres, les profils de tunnel et l’historique de NEXUS ?
it.Components=Componenti di rete:
it.Driver=Consenti a NEXUS di installare i driver di rete firmati WireGuard e Wintun all’avvio di un tunnel (facoltativo)
it.Startup=Avvia NEXUS con Windows (accanto all’orologio)
it.ServiceFailed=Impossibile avviare il servizio di NEXUS (codice %1). Il monitoraggio non funzionerà finché non è in esecuzione. Dettagli: C:\ProgramData\NEXUS\logs
it.Folder=Scegli una cartella in «Program Files». NEXUS viene eseguito con i diritti di sistema, quindi i suoi file devono trovarsi in un punto che solo gli amministratori possono modificare.
it.Info=NEXUS installa un servizio di Windows che viene eseguito con i diritti di sistema. Osserva le connessioni di rete e cambia le impostazioni di rete solo quando attivi una funzione.%n%nNon decifra HTTPS, non installa certificati e non invia dati di utilizzo.%n%nLa disinstallazione ripristina le impostazioni di rete originali.
it.InfoTitle=Cosa verrà installato
it.DeleteData=Eliminare anche le impostazioni, i profili dei tunnel e la cronologia di NEXUS?
nl.Components=Netwerkonderdelen:
nl.Driver=NEXUS mag de ondertekende netwerkstuurprogramma’s WireGuard en Wintun installeren wanneer een tunnel start (optioneel)
nl.Startup=NEXUS met Windows starten (naast de klok)
nl.ServiceFailed=De service van NEXUS kon niet worden gestart (code %1). Zonder deze service werkt het toezicht niet. Details: C:\ProgramData\NEXUS\logs
nl.Folder=Kies een map in ‘Program Files’. NEXUS draait met systeemrechten, dus de bestanden moeten op een plek staan die alleen beheerders kunnen wijzigen.
nl.Info=NEXUS installeert een Windows-service die met systeemrechten draait. Deze bekijkt netwerkverbindingen en wijzigt netwerkinstellingen alleen wanneer u een functie inschakelt.%n%nNEXUS ontsleutelt geen HTTPS, installeert geen certificaten en verstuurt geen gebruiksgegevens.%n%nBij verwijderen worden uw oorspronkelijke netwerkinstellingen hersteld.
nl.InfoTitle=Wat wordt geïnstalleerd
nl.DeleteData=Ook de instellingen, tunnelprofielen en geschiedenis van NEXUS verwijderen?
pl.Components=Składniki sieciowe:
pl.Driver=Zezwól programowi NEXUS na instalację podpisanych sterowników sieciowych WireGuard i Wintun przy uruchomieniu tunelu (opcjonalnie)
pl.Startup=Uruchamiaj NEXUS z systemem Windows (obok zegara)
pl.ServiceFailed=Nie udało się uruchomić usługi NEXUS (kod %1). Bez niej monitorowanie nie działa. Szczegóły: C:\ProgramData\NEXUS\logs
pl.Folder=Wybierz folder w „Program Files”. NEXUS działa z uprawnieniami systemu, więc jego pliki muszą być w miejscu, które mogą zmieniać tylko administratorzy.
pl.Info=NEXUS instaluje usługę systemu Windows, która działa z uprawnieniami systemu. Obserwuje połączenia sieciowe i zmienia ustawienia sieci tylko wtedy, gdy włączysz daną funkcję.%n%nNie odszyfrowuje HTTPS, nie instaluje certyfikatów i nie wysyła danych o użyciu.%n%nOdinstalowanie przywraca pierwotne ustawienia sieci.
pl.InfoTitle=Co zostanie zainstalowane
pl.DeleteData=Usunąć także ustawienia, profile tuneli i historię programu NEXUS?
pt.Components=Componentes de rede:
pt.Driver=Permitir que o NEXUS instale os drivers de rede assinados WireGuard e Wintun quando um túnel iniciar (opcional)
pt.Startup=Iniciar o NEXUS com o Windows (ao lado do relógio)
pt.ServiceFailed=Não foi possível iniciar o serviço do NEXUS (código %1). O monitoramento não funciona sem ele. Detalhes: C:\ProgramData\NEXUS\logs
pt.Folder=Escolha uma pasta dentro de “Program Files”. O NEXUS é executado com direitos do sistema, por isso seus arquivos precisam ficar em um local que só administradores podem alterar.
pt.Info=O NEXUS instala um serviço do Windows que é executado com direitos do sistema. Ele observa as conexões de rede e só altera as configurações de rede quando você ativa um recurso.%n%nEle não descriptografa HTTPS, não instala certificados e não envia dados de uso.%n%nA desinstalação restaura suas configurações de rede originais.
pt.InfoTitle=O que será instalado
pt.DeleteData=Excluir também as configurações, os perfis de túnel e o histórico do NEXUS?
tr.Components=Ağ bileşenleri:
tr.Driver=Bir tünel başladığında NEXUS imzalı WireGuard ve Wintun ağ sürücülerini yükleyebilsin (isteğe bağlı)
tr.Startup=NEXUS’u Windows ile başlat (saatin yanında)
tr.ServiceFailed=NEXUS hizmeti başlatılamadı (kod %1). Hizmet çalışmadan izleme yapılamaz. Ayrıntılar: C:\ProgramData\NEXUS\logs
tr.Folder=“Program Files” içinde bir klasör seçin. NEXUS sistem haklarıyla çalışır, bu yüzden dosyaları yalnızca yöneticilerin değiştirebileceği bir yerde olmalıdır.
tr.Info=NEXUS, sistem haklarıyla çalışan bir Windows hizmeti yükler. Hizmet ağ bağlantılarını izler ve ağ ayarlarını yalnızca siz bir özelliği açtığınızda değiştirir.%n%nHTTPS şifresini çözmez, sertifika yüklemez ve kullanım verisi göndermez.%n%nKaldırma işlemi özgün ağ ayarlarınızı geri yükler.
tr.InfoTitle=Neler yüklenecek
tr.DeleteData=NEXUS ayarları, tünel profilleri ve geçmişi de silinsin mi?
ru.Components=Сетевые компоненты:
ru.Driver=Разрешить NEXUS устанавливать подписанные сетевые драйверы WireGuard и Wintun при запуске туннеля (необязательно)
ru.Startup=Запускать NEXUS вместе с Windows (рядом с часами)
ru.ServiceFailed=Не удалось запустить службу NEXUS (код %1). Без неё наблюдение не работает. Подробности: C:\ProgramData\NEXUS\logs
ru.Folder=Выберите папку внутри «Program Files». NEXUS работает с правами системы, поэтому его файлы должны лежать там, где их могут менять только администраторы.
ru.Info=NEXUS устанавливает службу Windows, которая работает с правами системы. Она наблюдает за сетевыми подключениями и меняет настройки сети, только когда вы включаете какую-либо функцию.%n%nОна не расшифровывает HTTPS, не устанавливает сертификаты и не отправляет данные об использовании.%n%nПри удалении восстанавливаются исходные настройки сети.
ru.InfoTitle=Что будет установлено
ru.DeleteData=Удалить также настройки, профили туннелей и историю NEXUS?
uk.Components=Мережеві компоненти:
uk.Driver=Дозволити NEXUS встановлювати підписані мережеві драйвери WireGuard і Wintun під час запуску тунелю (необов’язково)
uk.Startup=Запускати NEXUS разом із Windows (біля годинника)
uk.ServiceFailed=Не вдалося запустити службу NEXUS (код %1). Без неї спостереження не працює. Докладно: C:\ProgramData\NEXUS\logs
uk.Folder=Виберіть папку всередині «Program Files». NEXUS працює з правами системи, тому його файли мають бути там, де їх можуть змінювати лише адміністратори.
uk.Info=NEXUS встановлює службу Windows, яка працює з правами системи. Вона спостерігає за мережевими з’єднаннями та змінює налаштування мережі, лише коли ви вмикаєте певну функцію.%n%nВона не розшифровує HTTPS, не встановлює сертифікати й не надсилає дані про використання.%n%nПід час видалення відновлюються початкові налаштування мережі.
uk.InfoTitle=Що буде встановлено
uk.DeleteData=Видалити також налаштування, профілі тунелів та історію NEXUS?
ko.Components=네트워크 구성 요소:
ko.Driver=터널을 시작할 때 NEXUS가 서명된 WireGuard 및 Wintun 네트워크 드라이버를 설치하도록 허용(선택 사항)
ko.Startup=Windows와 함께 NEXUS 시작(시계 옆)
ko.ServiceFailed=NEXUS 서비스를 시작할 수 없습니다(코드 %1). 서비스가 실행되어야 모니터링이 작동합니다. 자세한 정보: C:\ProgramData\NEXUS\logs
ko.Folder=“Program Files” 안의 폴더를 선택하세요. NEXUS는 시스템 권한으로 실행되므로 관리자만 변경할 수 있는 위치에 파일이 있어야 합니다.
ko.Info=NEXUS는 시스템 권한으로 실행되는 Windows 서비스를 설치합니다. 이 서비스는 네트워크 연결을 살펴보고, 사용자가 기능을 켤 때만 네트워크 설정을 변경합니다.%n%nHTTPS를 해독하거나 인증서를 설치하거나 사용 데이터를 보내지 않습니다.%n%n제거하면 원래 네트워크 설정으로 복원됩니다.
ko.InfoTitle=설치되는 항목
ko.DeleteData=NEXUS 설정, 터널 프로필 및 기록도 삭제할까요?
ja.Components=ネットワーク コンポーネント:
ja.Driver=トンネルの開始時に、署名済みのネットワーク ドライバー WireGuard と Wintun のインストールを NEXUS に許可する（任意）
ja.Startup=Windows と同時に NEXUS を起動する（時計の横）
ja.ServiceFailed=NEXUS のサービスを開始できませんでした（コード %1）。サービスが動くまで監視は機能しません。詳細: C:\ProgramData\NEXUS\logs
ja.Folder=「Program Files」の中のフォルダーを選んでください。NEXUS はシステム権限で動くため、ファイルは管理者だけが変更できる場所に置く必要があります。
ja.Info=NEXUS は、システム権限で動く Windows サービスをインストールします。ネットワーク接続を監視し、機能をオンにしたときだけネットワーク設定を変更します。%n%nHTTPS の解読、証明書のインストール、利用データの送信は行いません。%n%nアンインストールすると、元のネットワーク設定に戻ります。
ja.InfoTitle=インストールされるもの
ja.DeleteData=NEXUS の設定、トンネルのプロファイル、履歴も削除しますか？
bg.Components=Мрежови компоненти:
bg.Driver=Разреши на NEXUS да инсталира подписаните мрежови драйвери WireGuard и Wintun при стартиране на тунел (по избор)
bg.Startup=Стартирай NEXUS с Windows (в областта за уведомяване)
bg.ServiceFailed=Услугата на NEXUS не можа да се стартира (код %1). Наблюдението няма да работи, докато тя не заработи. Подробности: C:\ProgramData\NEXUS\logs
bg.Folder=Изберете папка в „Program Files“. NEXUS работи със системни права, затова файловете му трябва да са на място, което само администратори могат да променят.
bg.Info=NEXUS инсталира услуга на Windows, която работи със системни права. Тя наблюдава мрежовите връзки и променя мрежови настройки само когато включите функция.%n%nНе дешифрира HTTPS, не инсталира сертификати и не изпраща данни за използването.%n%nДеинсталирането възстановява първоначалните ви мрежови настройки.
bg.InfoTitle=Какво ще бъде инсталирано
bg.DeleteData=Да се изтрият ли и настройките, профилите на тунели и историята на NEXUS?
ca.Components=Components de xarxa:
ca.Driver=Permet que NEXUS instal·li els controladors de xarxa signats WireGuard i Wintun quan s'iniciï un túnel (opcional)
ca.Startup=Inicia NEXUS amb Windows (a la safata)
ca.ServiceFailed=No s'ha pogut iniciar el servei de NEXUS (codi %1). La supervisió no funcionarà fins que s'executi. Detalls: C:\ProgramData\NEXUS\logs
ca.Folder=Trieu una carpeta dins de «Program Files». NEXUS s'executa amb drets de sistema, per això els seus fitxers han de ser en un lloc que només puguin canviar els administradors.
ca.Info=NEXUS instal·la un servei de Windows que s'executa amb drets de sistema. Observa les connexions de xarxa i només canvia la configuració de xarxa quan activeu una funció.%n%nNo desxifra HTTPS, no instal·la certificats ni envia dades d'ús.%n%nEn desinstal·lar-lo es restaura la configuració de xarxa original.
ca.InfoTitle=Què s'instal·larà
ca.DeleteData=Voleu suprimir també la configuració, els perfils de túnel i l'historial de NEXUS?
cs.Components=Síťové součásti:
cs.Driver=Povolit aplikaci NEXUS nainstalovat podepsané síťové ovladače WireGuard a Wintun při spuštění tunelu (volitelné)
cs.Startup=Spouštět NEXUS s Windows (v oznamovací oblasti)
cs.ServiceFailed=Službu NEXUS se nepodařilo spustit (kód %1). Dokud nepoběží, sledování nebude fungovat. Podrobnosti: C:\ProgramData\NEXUS\logs
cs.Folder=Vyberte složku uvnitř „Program Files“. NEXUS běží se systémovými právy, proto jeho soubory musí být na místě, které mohou měnit jen správci.
cs.Info=NEXUS nainstaluje službu systému Windows, která běží se systémovými právy. Sleduje síťová připojení a nastavení sítě mění, jen když zapnete některou funkci.%n%nNedešifruje HTTPS, neinstaluje certifikáty a neodesílá údaje o používání.%n%nOdinstalace obnoví původní nastavení sítě.
cs.InfoTitle=Co se nainstaluje
cs.DeleteData=Odstranit také nastavení, profily tunelů a historii aplikace NEXUS?
da.Components=Netværkskomponenter:
da.Driver=Lad NEXUS installere de signerede netværksdrivere WireGuard og Wintun, når en tunnel starter (valgfrit)
da.Startup=Start NEXUS sammen med Windows (i meddelelsesområdet)
da.ServiceFailed=NEXUS-tjenesten kunne ikke startes (kode %1). Overvågningen virker ikke, før den kører. Detaljer: C:\ProgramData\NEXUS\logs
da.Folder=Vælg en mappe i "Program Files". NEXUS kører med systemrettigheder, så filerne skal ligge et sted, som kun administratorer kan ændre.
da.Info=NEXUS installerer en Windows-tjeneste, der kører med systemrettigheder. Den holder øje med netværksforbindelser og ændrer kun netværksindstillinger, når du slår en funktion til.%n%nDen dekrypterer ikke HTTPS, installerer ikke certifikater og sender ikke brugsdata.%n%nAfinstallation gendanner dine oprindelige netværksindstillinger.
da.InfoTitle=Hvad der installeres
da.DeleteData=Skal indstillinger, tunnelprofiler og historik i NEXUS også slettes?
fi.Components=Verkko-osat:
fi.Driver=Salli NEXUSin asentaa allekirjoitetut WireGuard- ja Wintun-verkko-ohjaimet, kun tunneli käynnistyy (valinnainen)
fi.Startup=Käynnistä NEXUS Windowsin mukana (ilmaisinalueelle)
fi.ServiceFailed=NEXUS-palvelua ei voitu käynnistää (koodi %1). Valvonta ei toimi ennen kuin palvelu on käynnissä. Lisätietoja: C:\ProgramData\NEXUS\logs
fi.Folder=Valitse kansio ”Program Files” -kansion sisältä. NEXUS toimii järjestelmän oikeuksin, joten sen tiedostojen on oltava paikassa, jota vain järjestelmänvalvojat voivat muuttaa.
fi.Info=NEXUS asentaa Windows-palvelun, joka toimii järjestelmän oikeuksin. Se tarkkailee verkkoyhteyksiä ja muuttaa verkkoasetuksia vain, kun otat jonkin toiminnon käyttöön.%n%nSe ei pura HTTPS-salausta, asenna varmenteita eikä lähetä käyttötietoja.%n%nAsennuksen poistaminen palauttaa alkuperäiset verkkoasetukset.
fi.InfoTitle=Mitä asennetaan
fi.DeleteData=Poistetaanko myös NEXUSin asetukset, tunneliprofiilit ja historia?
he.Components=רכיבי רשת:
he.Driver=אפשר ל-NEXUS להתקין את מנהלי ההתקן החתומים WireGuard ו-Wintun כשמנהרה מופעלת (רשות)
he.Startup=הפעל את NEXUS עם Windows (באזור ההודעות)
he.ServiceFailed=לא ניתן היה להפעיל את השירות של NEXUS (קוד %1). הניטור לא יפעל עד שהשירות ירוץ. פרטים: C:\ProgramData\NEXUS\logs
he.Folder=בחר תיקייה בתוך "Program Files". NEXUS פועל בהרשאות מערכת, ולכן הקבצים שלו חייבים להיות במקום שרק מנהלי מערכת יכולים לשנות.
he.Info=NEXUS מתקין שירות Windows שפועל בהרשאות מערכת. הוא עוקב אחר חיבורי רשת, ומשנה הגדרות רשת רק כשאתה מפעיל תכונה.%n%nהוא אינו מפענח HTTPS, אינו מתקין אישורים ואינו שולח נתוני שימוש.%n%nהסרת ההתקנה משחזרת את הגדרות הרשת המקוריות.
he.InfoTitle=מה יותקן
he.DeleteData=למחוק גם את ההגדרות, פרופילי המנהרות וההיסטוריה של NEXUS?
hu.Components=Hálózati összetevők:
hu.Driver=A NEXUS telepítheti az aláírt WireGuard és Wintun hálózati illesztőprogramokat, amikor egy alagút elindul (nem kötelező)
hu.Startup=A NEXUS indítása a Windowszal (az értesítési területen)
hu.ServiceFailed=A NEXUS szolgáltatást nem sikerült elindítani (kód: %1). A figyelés nem működik, amíg a szolgáltatás nem fut. Részletek: C:\ProgramData\NEXUS\logs
hu.Folder=Válasszon egy mappát a „Program Files” mappában. A NEXUS rendszerjogokkal fut, ezért a fájljainak olyan helyen kell lenniük, amelyet csak rendszergazdák módosíthatnak.
hu.Info=A NEXUS egy rendszerjogokkal futó Windows-szolgáltatást telepít. Figyeli a hálózati kapcsolatokat, és csak akkor módosít hálózati beállításokat, ha Ön bekapcsol egy funkciót.%n%nNem fejti vissza a HTTPS-t, nem telepít tanúsítványokat, és nem küld használati adatokat.%n%nAz eltávolítás visszaállítja az eredeti hálózati beállításokat.
hu.InfoTitle=Mi lesz telepítve
hu.DeleteData=Törli a NEXUS beállításait, alagútprofiljait és előzményeit is?
hy.Components=Ցանցի բաղադրիչներ՝
hy.Driver=Թույլատրել NEXUS-ին տեղադրել WireGuard և Wintun ստորագրված ցանցային դրայվերները, երբ թունելը միանում է (ըստ ցանկության)
hy.Startup=Գործարկել NEXUS-ը Windows-ի հետ (ծանուցումների տիրույթում)
hy.ServiceFailed=Հնարավոր չեղավ գործարկել NEXUS ծառայությունը (կոդ՝ %1)։ Քանի դեռ այն չի աշխատում, հսկումը չի գործի։ Մանրամասներ՝ C:\ProgramData\NEXUS\logs
hy.Folder=Ընտրեք պանակ «Program Files»-ի ներսում։ NEXUS-ն աշխատում է համակարգի իրավունքներով, ուստի նրա ֆայլերը պետք է լինեն այնտեղ, որտեղ միայն ադմինիստրատորները կարող են փոփոխություն անել։
hy.Info=NEXUS-ը տեղադրում է Windows-ի ծառայություն, որն աշխատում է համակարգի իրավունքներով։ Այն հետևում է ցանցային կապերին և փոխում է ցանցի կարգավորումները միայն այն ժամանակ, երբ դուք միացնում եք որևէ գործառույթ։%n%nԱյն չի վերծանում HTTPS-ը, չի տեղադրում վկայագրեր և չի ուղարկում օգտագործման տվյալներ։%n%nՀեռացնելիս վերականգնվում են ցանցի սկզբնական կարգավորումները։
hy.InfoTitle=Ինչ է տեղադրվելու
hy.DeleteData=Ջնջե՞լ նաև NEXUS-ի կարգավորումները, թունելների պրոֆիլները և պատմությունը։
nb.Components=Nettverkskomponenter:
nb.Driver=La NEXUS installere de signerte nettverksdriverne WireGuard og Wintun når en tunnel starter (valgfritt)
nb.Startup=Start NEXUS sammen med Windows (i systemstatusfeltet)
nb.ServiceFailed=NEXUS-tjenesten kunne ikke startes (kode %1). Overvåkingen virker ikke før den kjører. Detaljer: C:\ProgramData\NEXUS\logs
nb.Folder=Velg en mappe i «Program Files». NEXUS kjører med systemrettigheter, så filene må ligge et sted som bare administratorer kan endre.
nb.Info=NEXUS installerer en Windows-tjeneste som kjører med systemrettigheter. Den følger med på nettverkstilkoblinger og endrer nettverksinnstillinger bare når du slår på en funksjon.%n%nDen dekrypterer ikke HTTPS, installerer ikke sertifikater og sender ikke bruksdata.%n%nAvinstallering gjenoppretter de opprinnelige nettverksinnstillingene.
nb.InfoTitle=Hva som installeres
nb.DeleteData=Vil du også slette innstillingene, tunnelprofilene og historikken til NEXUS?
ptpt.Components=Componentes de rede:
ptpt.Driver=Permitir que o NEXUS instale os controladores de rede assinados WireGuard e Wintun quando um túnel é iniciado (opcional)
ptpt.Startup=Iniciar o NEXUS com o Windows (na área de notificação)
ptpt.ServiceFailed=Não foi possível iniciar o serviço do NEXUS (código %1). A monitorização não funcionará enquanto ele não estiver em execução. Detalhes: C:\ProgramData\NEXUS\logs
ptpt.Folder=Escolha uma pasta dentro de "Program Files". O NEXUS é executado com direitos de sistema, por isso os seus ficheiros têm de estar num local que só os administradores possam alterar.
ptpt.Info=O NEXUS instala um serviço do Windows que é executado com direitos de sistema. Observa as ligações de rede e só altera definições de rede quando ativa uma funcionalidade.%n%nNão desencripta HTTPS, não instala certificados nem envia dados de utilização.%n%nA desinstalação repõe as definições de rede originais.
ptpt.InfoTitle=O que será instalado
ptpt.DeleteData=Eliminar também as definições, os perfis de túnel e o histórico do NEXUS?
sk.Components=Sieťové súčasti:
sk.Driver=Povoliť aplikácii NEXUS nainštalovať podpísané sieťové ovládače WireGuard a Wintun pri spustení tunela (voliteľné)
sk.Startup=Spúšťať NEXUS so systémom Windows (v oblasti oznámení)
sk.ServiceFailed=Službu NEXUS sa nepodarilo spustiť (kód %1). Kým nepobeží, sledovanie nebude fungovať. Podrobnosti: C:\ProgramData\NEXUS\logs
sk.Folder=Vyberte priečinok vnútri „Program Files“. NEXUS beží so systémovými právami, preto jeho súbory musia byť na mieste, ktoré môžu meniť len správcovia.
sk.Info=NEXUS nainštaluje službu systému Windows, ktorá beží so systémovými právami. Sleduje sieťové pripojenia a nastavenia siete mení, len keď zapnete niektorú funkciu.%n%nNedešifruje HTTPS, neinštaluje certifikáty a neodosiela údaje o používaní.%n%nOdinštalovanie obnoví pôvodné nastavenia siete.
sk.InfoTitle=Čo sa nainštaluje
sk.DeleteData=Odstrániť aj nastavenia, profily tunelov a históriu aplikácie NEXUS?
sl.Components=Omrežne komponente:
sl.Driver=Dovoli, da NEXUS namesti podpisana omrežna gonilnika WireGuard in Wintun, ko se predor zažene (izbirno)
sl.Startup=Zaženi NEXUS skupaj z Windows (v območju za obvestila)
sl.ServiceFailed=Storitve NEXUS ni bilo mogoče zagnati (koda %1). Dokler ne deluje, nadzor ne bo deloval. Podrobnosti: C:\ProgramData\NEXUS\logs
sl.Folder=Izberite mapo znotraj »Program Files«. NEXUS teče s sistemskimi pravicami, zato morajo biti njegove datoteke na mestu, ki ga lahko spreminjajo samo skrbniki.
sl.Info=NEXUS namesti storitev Windows, ki teče s sistemskimi pravicami. Spremlja omrežne povezave in spreminja omrežne nastavitve samo, ko vklopite katero od funkcij.%n%nNe dešifrira HTTPS, ne namešča potrdil in ne pošilja podatkov o uporabi.%n%nOdstranitev povrne prvotne omrežne nastavitve.
sl.InfoTitle=Kaj bo nameščeno
sl.DeleteData=Želite izbrisati tudi nastavitve, profile predorov in zgodovino programa NEXUS?
sv.Components=Nätverkskomponenter:
sv.Driver=Låt NEXUS installera de signerade nätverksdrivrutinerna WireGuard och Wintun när en tunnel startar (valfritt)
sv.Startup=Starta NEXUS med Windows (i meddelandefältet)
sv.ServiceFailed=NEXUS-tjänsten kunde inte startas (kod %1). Övervakningen fungerar inte förrän den körs. Detaljer: C:\ProgramData\NEXUS\logs
sv.Folder=Välj en mapp i ”Program Files”. NEXUS körs med systemrättigheter, så filerna måste ligga på en plats som bara administratörer kan ändra.
sv.Info=NEXUS installerar en Windows-tjänst som körs med systemrättigheter. Den bevakar nätverksanslutningar och ändrar nätverksinställningar bara när du slår på en funktion.%n%nDen dekrypterar inte HTTPS, installerar inga certifikat och skickar inga användningsdata.%n%nAvinstallation återställer dina ursprungliga nätverksinställningar.
sv.InfoTitle=Vad som installeras
sv.DeleteData=Vill du även ta bort inställningar, tunnelprofiler och historik för NEXUS?
ta.Components=பிணையக் கூறுகள்:
ta.Driver=சுரங்கம் தொடங்கும்போது கையொப்பமிடப்பட்ட WireGuard, Wintun பிணைய இயக்கிகளை நிறுவ NEXUS-ஐ அனுமதி (விருப்பத்தேர்வு)
ta.Startup=Windows உடன் NEXUS-ஐத் தொடங்கு (அறிவிப்புப் பகுதியில்)
ta.ServiceFailed=NEXUS சேவையைத் தொடங்க முடியவில்லை (குறியீடு %1). அது இயங்கும் வரை கண்காணிப்பு வேலை செய்யாது. விவரங்கள்: C:\ProgramData\NEXUS\logs
ta.Folder="Program Files" உள்ளே ஒரு கோப்புறையைத் தேர்ந்தெடுக்கவும். NEXUS கணினி உரிமைகளுடன் இயங்குவதால், நிர்வாகிகள் மட்டுமே மாற்றக்கூடிய இடத்தில் அதன் கோப்புகள் இருக்க வேண்டும்.
ta.Info=கணினி உரிமைகளுடன் இயங்கும் ஒரு Windows சேவையை NEXUS நிறுவுகிறது. அது பிணைய இணைப்புகளைக் கவனிக்கிறது; நீங்கள் ஒரு வசதியை இயக்கும்போது மட்டுமே பிணைய அமைப்புகளை மாற்றுகிறது.%n%nஅது HTTPS-ஐ மறைநீக்காது, சான்றிதழ்களை நிறுவாது, பயன்பாட்டுத் தரவை அனுப்பாது.%n%nநிறுவல் நீக்கினால் உங்கள் அசல் பிணைய அமைப்புகள் மீட்கப்படும்.
ta.InfoTitle=என்ன நிறுவப்படும்
ta.DeleteData=NEXUS அமைப்புகள், சுரங்க சுயவிவரங்கள், வரலாறு ஆகியவற்றையும் நீக்கவா?
th.Components=ส่วนประกอบเครือข่าย:
th.Driver=อนุญาตให้ NEXUS ติดตั้งไดรเวอร์เครือข่าย WireGuard และ Wintun ที่ลงนามแล้วเมื่อเริ่มอุโมงค์ (ไม่บังคับ)
th.Startup=เริ่ม NEXUS พร้อม Windows (ในพื้นที่แจ้งเตือน)
th.ServiceFailed=เริ่มบริการ NEXUS ไม่ได้ (รหัส %1) การเฝ้าดูจะไม่ทำงานจนกว่าบริการจะทำงาน รายละเอียด: C:\ProgramData\NEXUS\logs
th.Folder=เลือกโฟลเดอร์ภายใน "Program Files" NEXUS ทำงานด้วยสิทธิ์ของระบบ ไฟล์จึงต้องอยู่ในที่ที่ผู้ดูแลระบบเท่านั้นเปลี่ยนได้
th.Info=NEXUS ติดตั้งบริการ Windows ที่ทำงานด้วยสิทธิ์ของระบบ บริการนี้เฝ้าดูการเชื่อมต่อเครือข่าย และเปลี่ยนการตั้งค่าเครือข่ายเฉพาะเมื่อคุณเปิดใช้คุณสมบัติ%n%nไม่ถอดรหัส HTTPS ไม่ติดตั้งใบรับรอง และไม่ส่งข้อมูลการใช้งาน%n%nการถอนการติดตั้งจะคืนค่าการตั้งค่าเครือข่ายเดิมของคุณ
th.InfoTitle=สิ่งที่จะติดตั้ง
th.DeleteData=ลบการตั้งค่า โปรไฟล์อุโมงค์ และประวัติของ NEXUS ด้วยหรือไม่

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "startup"; Description: "{cm:Startup}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "driver"; Description: "{cm:Driver}"; GroupDescription: "{cm:Components}"; Flags: unchecked

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{autoprograms}\NEXUS"; Filename: "{app}\Nexus.exe"
Name: "{autodesktop}\NEXUS"; Filename: "{app}\Nexus.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Nexus.exe"; Parameters: "--startup on"; Tasks: startup; Flags: runasoriginaluser runhidden waituntilterminated; StatusMsg: "NEXUS"
Filename: "{app}\Nexus.exe"; Description: "{cm:LaunchProgram,NEXUS}"; Flags: runasoriginaluser nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\Nexus.exe"; Parameters: "--exit"; RunOnceId: "exit"; Flags: runhidden
Filename: "{app}\Nexus.exe"; Parameters: "--startup off"; RunOnceId: "startup"; Flags: runhidden
; Stops and removes the service, restores the network configuration and removes the drivers.
Filename: "{app}\Nexus.Service.exe"; Parameters: "--uninstall"; RunOnceId: "service"; Flags: runhidden

[Code]
procedure InitializeWizard;
begin
  CreateOutputMsgPage(wpWelcome, CustomMessage('InfoTitle'), 'NEXUS', CustomMessage('Info'));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var Code: Integer;
begin
  // Windows runs the service from this folder with full rights, so only administrators may change its files.
  if Pos(Lowercase(ExpandConstant('{autopf}\')), Lowercase(ExpandConstant('{app}\'))) <> 1 then begin
    Result := CustomMessage('Folder');
    exit;
  end;
  // Upgrade: the old service puts the network back before its files are replaced.
  if FileExists(ExpandConstant('{app}\Nexus.exe')) then
    Exec(ExpandConstant('{app}\Nexus.exe'), '--exit', '', SW_HIDE, ewWaitUntilTerminated, Code);
  if FileExists(ExpandConstant('{app}\Nexus.Service.exe')) then
    Exec(ExpandConstant('{app}\Nexus.Service.exe'), '--stop', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var Code: Integer; Args: String;
begin
  if CurStep <> ssPostInstall then exit;
  Args := '--install';
  if WizardIsTaskSelected('driver') then Args := Args + ' --consent-driver';
  if not Exec(ExpandConstant('{app}\Nexus.Service.exe'), Args, '', SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
    SuppressibleMsgBox(FmtMessage(CustomMessage('ServiceFailed'), [IntToStr(Code)]), mbError, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
begin
  if Step <> usPostUninstall then exit;
  // Silent uninstall keeps the data unless /DELETEDATA is given.
  if (Pos('/DELETEDATA', Uppercase(GetCmdTail)) > 0) or (not UninstallSilent and (MsgBox(CustomMessage('DeleteData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES)) then
  begin
    DelTree(ExpandConstant('{commonappdata}\NEXUS'), True, True, True);
    DelTree(ExpandConstant('{localappdata}\NEXUS'), True, True, True);
  end;
end;
