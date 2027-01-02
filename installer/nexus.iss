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
