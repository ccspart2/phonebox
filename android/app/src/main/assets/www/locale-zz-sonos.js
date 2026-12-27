// PhoneBox interface translations for Settings › Now playing › Sonos (#2555). See docs/DEVELOPMENT.md for the locale checks.
// Loads after locale-zz-night.js and uses its deep merge (check-release.py parses the literal below).
window.PhoneBoxLocaleData = Object.assign(pbNightMerge(window.PhoneBoxLocaleData || {}, {
  "en": {
    "strings": {
      "s.sonos.enable": "Show what a Sonos speaker plays too",
      "s.sonos.hint": "For a Sonos speaker on your local network. Enter its IP address, as your router or the Sonos app lists it; for a group, the speaker that leads it. What plays on this computer comes first. The buttons of Now playing do not control Sonos.",
      "s.sonos.ok": "The speaker answers.",
      "s.sonos.err.config": "Enter the name or the address of a speaker on your local network, without http://",
      "s.sonos.err.follower": "This speaker follows another one in a group. Enter the address of the speaker that leads the group.",
      "s.sonos.err.notSonos": "That address does not answer like a Sonos speaker",
      "s.sonos.err.unreachable": "The speaker can't be reached. Is it on, and on this network?"
    }
  },
  "tr": {
    "strings": {
      "s.sonos.enable": "Bir Sonos hoparlörde çalanı da göster",
      "s.sonos.hint": "Yerel ağınızdaki bir Sonos hoparlör için. IP adresini yönlendiricinizin veya Sonos uygulamasının gösterdiği gibi girin; grup için grubu yöneten hoparlörünkini girin. Bu bilgisayarda çalan önce gelir. Şimdi çalıyor düğmeleri Sonos'u yönetmez.",
      "s.sonos.ok": "Hoparlör yanıt veriyor.",
      "s.sonos.err.config": "Yerel ağınızdaki bir hoparlörün adını veya adresini http:// olmadan girin",
      "s.sonos.err.follower": "Bu hoparlör bir grupta başka bir hoparlörü izliyor. Grubu yöneten hoparlörün adresini girin.",
      "s.sonos.err.notSonos": "Bu adres bir Sonos hoparlör gibi yanıt vermiyor",
      "s.sonos.err.unreachable": "Hoparlöre ulaşılamıyor. Açık mı ve bu ağda mı?"
    }
  },
  "de": {
    "strings": {
      "s.sonos.enable": "Auch zeigen, was ein Sonos-Lautsprecher spielt",
      "s.sonos.hint": "Für einen Sonos-Lautsprecher in Ihrem lokalen Netzwerk. Geben Sie seine IP-Adresse ein, wie Ihr Router oder die Sonos-App sie anzeigt; bei einer Gruppe die des Lautsprechers, der sie führt. Was auf diesem Computer läuft, kommt zuerst. Die Tasten des Widgets steuern Sonos nicht.",
      "s.sonos.ok": "Der Lautsprecher antwortet.",
      "s.sonos.err.config": "Geben Sie den Namen oder die Adresse eines Lautsprechers in Ihrem lokalen Netzwerk ein, ohne http://",
      "s.sonos.err.follower": "Dieser Lautsprecher folgt in einer Gruppe einem anderen. Geben Sie die Adresse des Lautsprechers ein, der die Gruppe führt.",
      "s.sonos.err.notSonos": "Diese Adresse antwortet nicht wie ein Sonos-Lautsprecher",
      "s.sonos.err.unreachable": "Der Lautsprecher ist nicht erreichbar. Ist er eingeschaltet und in diesem Netzwerk?"
    }
  },
  "fr": {
    "strings": {
      "s.sonos.enable": "Afficher aussi ce que lit une enceinte Sonos",
      "s.sonos.hint": "Pour une enceinte Sonos de votre réseau local. Saisissez son adresse IP, telle que l'affiche votre routeur ou l'application Sonos ; pour un groupe, celle de l'enceinte qui le dirige. Ce qui est lu sur cet ordinateur passe en premier. Les boutons du widget ne commandent pas Sonos.",
      "s.sonos.ok": "L'enceinte répond.",
      "s.sonos.err.config": "Saisissez le nom ou l'adresse d'une enceinte de votre réseau local, sans http://",
      "s.sonos.err.follower": "Cette enceinte en suit une autre dans un groupe. Saisissez l'adresse de l'enceinte qui dirige le groupe.",
      "s.sonos.err.notSonos": "Cette adresse ne répond pas comme une enceinte Sonos",
      "s.sonos.err.unreachable": "L'enceinte est injoignable. Est-elle allumée et sur ce réseau ?"
    }
  },
  "es": {
    "strings": {
      "s.sonos.enable": "Mostrar también lo que reproduce un altavoz Sonos",
      "s.sonos.hint": "Para un altavoz Sonos de tu red local. Escribe su dirección IP, tal como la muestra tu router o la aplicación Sonos; si es un grupo, la del altavoz que lo dirige. Lo que suena en este ordenador va primero. Los botones del widget no controlan Sonos.",
      "s.sonos.ok": "El altavoz responde.",
      "s.sonos.err.config": "Escribe el nombre o la dirección de un altavoz de tu red local, sin http://",
      "s.sonos.err.follower": "Este altavoz sigue a otro en un grupo. Escribe la dirección del altavoz que dirige el grupo.",
      "s.sonos.err.notSonos": "Esa dirección no responde como un altavoz Sonos",
      "s.sonos.err.unreachable": "No se puede conectar con el altavoz. ¿Está encendido y en esta red?"
    }
  },
  "it": {
    "strings": {
      "s.sonos.enable": "Mostra anche ciò che riproduce un altoparlante Sonos",
      "s.sonos.hint": "Per un altoparlante Sonos nella tua rete locale. Inserisci il suo indirizzo IP, come lo mostra il router o l'app Sonos; per un gruppo, quello dell'altoparlante che lo guida. Ciò che suona su questo computer viene prima. I pulsanti del widget non controllano Sonos.",
      "s.sonos.ok": "L'altoparlante risponde.",
      "s.sonos.err.config": "Inserisci il nome o l'indirizzo di un altoparlante della tua rete locale, senza http://",
      "s.sonos.err.follower": "Questo altoparlante ne segue un altro in un gruppo. Inserisci l'indirizzo dell'altoparlante che guida il gruppo.",
      "s.sonos.err.notSonos": "Questo indirizzo non risponde come un altoparlante Sonos",
      "s.sonos.err.unreachable": "L'altoparlante non è raggiungibile. È acceso e in questa rete?"
    }
  },
  "pt": {
    "strings": {
      "s.sonos.enable": "Mostrar também o que uma coluna Sonos reproduz",
      "s.sonos.hint": "Para uma coluna Sonos na sua rede local. Introduza o endereço IP dela, tal como o router ou a aplicação Sonos o mostra; para um grupo, o da coluna que o lidera. O que toca neste computador vem primeiro. Os botões do widget não controlam a Sonos.",
      "s.sonos.ok": "A coluna responde.",
      "s.sonos.err.config": "Introduza o nome ou o endereço de uma coluna da sua rede local, sem http://",
      "s.sonos.err.follower": "Esta coluna segue outra num grupo. Introduza o endereço da coluna que lidera o grupo.",
      "s.sonos.err.notSonos": "Esse endereço não responde como uma coluna Sonos",
      "s.sonos.err.unreachable": "Não é possível contactar a coluna. Está ligada e nesta rede?"
    }
  },
  "pt-BR": {
    "strings": {
      "s.sonos.enable": "Mostrar também o que uma caixa de som Sonos reproduz",
      "s.sonos.hint": "Para uma caixa de som Sonos na sua rede local. Digite o endereço IP dela, como o roteador ou o app Sonos o mostra; para um grupo, o da caixa que o lidera. O que toca neste computador vem primeiro. Os botões do widget não controlam a Sonos.",
      "s.sonos.ok": "A caixa de som responde.",
      "s.sonos.err.config": "Digite o nome ou o endereço de uma caixa de som da sua rede local, sem http://",
      "s.sonos.err.follower": "Esta caixa de som segue outra em um grupo. Digite o endereço da caixa que lidera o grupo.",
      "s.sonos.err.notSonos": "Esse endereço não responde como uma caixa de som Sonos",
      "s.sonos.err.unreachable": "Não foi possível acessar a caixa de som. Ela está ligada e nesta rede?"
    }
  },
  "ro": {
    "strings": {
      "s.sonos.enable": "Arată și ce redă o boxă Sonos",
      "s.sonos.hint": "Pentru o boxă Sonos din rețeaua locală. Introduceți adresa ei IP, așa cum o afișează routerul sau aplicația Sonos; pentru un grup, pe cea a boxei care îl conduce. Ce se redă pe acest computer are prioritate. Butoanele widgetului nu controlează Sonos.",
      "s.sonos.ok": "Boxa răspunde.",
      "s.sonos.err.config": "Introduceți numele sau adresa unei boxe din rețeaua locală, fără http://",
      "s.sonos.err.follower": "Această boxă urmează alta într-un grup. Introduceți adresa boxei care conduce grupul.",
      "s.sonos.err.notSonos": "Această adresă nu răspunde ca o boxă Sonos",
      "s.sonos.err.unreachable": "Boxa nu poate fi contactată. Este pornită și în această rețea?"
    }
  },
  "nl": {
    "strings": {
      "s.sonos.enable": "Ook tonen wat een Sonos-speaker afspeelt",
      "s.sonos.hint": "Voor een Sonos-speaker in je lokale netwerk. Voer het IP-adres in zoals je router of de Sonos-app het toont; bij een groep dat van de speaker die de groep leidt. Wat op deze computer speelt, gaat voor. De knoppen van de widget bedienen Sonos niet.",
      "s.sonos.ok": "De speaker antwoordt.",
      "s.sonos.err.config": "Voer de naam of het adres in van een speaker in je lokale netwerk, zonder http://",
      "s.sonos.err.follower": "Deze speaker volgt een andere in een groep. Voer het adres in van de speaker die de groep leidt.",
      "s.sonos.err.notSonos": "Dat adres antwoordt niet zoals een Sonos-speaker",
      "s.sonos.err.unreachable": "De speaker is niet bereikbaar. Staat hij aan en zit hij in dit netwerk?"
    }
  },
  "pl": {
    "strings": {
      "s.sonos.enable": "Pokazuj też to, co odtwarza głośnik Sonos",
      "s.sonos.hint": "Dla głośnika Sonos w sieci lokalnej. Wpisz jego adres IP, tak jak pokazuje go router lub aplikacja Sonos; w przypadku grupy adres głośnika, który nią kieruje. To, co gra na tym komputerze, ma pierwszeństwo. Przyciski widżetu nie sterują Sonos.",
      "s.sonos.ok": "Głośnik odpowiada.",
      "s.sonos.err.config": "Wpisz nazwę lub adres głośnika w sieci lokalnej, bez http://",
      "s.sonos.err.follower": "Ten głośnik podąża w grupie za innym. Wpisz adres głośnika, który kieruje grupą.",
      "s.sonos.err.notSonos": "Ten adres nie odpowiada jak głośnik Sonos",
      "s.sonos.err.unreachable": "Nie można połączyć się z głośnikiem. Czy jest włączony i w tej sieci?"
    }
  },
  "ru": {
    "strings": {
      "s.sonos.enable": "Показывать и то, что играет на колонке Sonos",
      "s.sonos.hint": "Для колонки Sonos в вашей локальной сети. Введите её IP-адрес, как его показывает роутер или приложение Sonos; для группы — адрес колонки, которая её ведёт. То, что играет на этом компьютере, показывается в первую очередь. Кнопки виджета не управляют Sonos.",
      "s.sonos.ok": "Колонка отвечает.",
      "s.sonos.err.config": "Введите имя или адрес колонки в локальной сети, без http://",
      "s.sonos.err.follower": "Эта колонка следует за другой в группе. Введите адрес колонки, которая ведёт группу.",
      "s.sonos.err.notSonos": "Этот адрес отвечает не как колонка Sonos",
      "s.sonos.err.unreachable": "Колонка недоступна. Она включена и находится в этой сети?"
    }
  },
  "el": {
    "strings": {
      "s.sonos.enable": "Εμφάνιση και όσων παίζει ένα ηχείο Sonos",
      "s.sonos.hint": "Για ένα ηχείο Sonos στο τοπικό σας δίκτυο. Εισαγάγετε τη διεύθυνση IP του, όπως τη δείχνει ο δρομολογητής ή η εφαρμογή Sonos· για μια ομάδα, του ηχείου που την οδηγεί. Ό,τι παίζει σε αυτόν τον υπολογιστή προηγείται. Τα κουμπιά του widget δεν ελέγχουν το Sonos.",
      "s.sonos.ok": "Το ηχείο απαντά.",
      "s.sonos.err.config": "Εισαγάγετε το όνομα ή τη διεύθυνση ενός ηχείου στο τοπικό σας δίκτυο, χωρίς http://",
      "s.sonos.err.follower": "Αυτό το ηχείο ακολουθεί ένα άλλο σε μια ομάδα. Εισαγάγετε τη διεύθυνση του ηχείου που οδηγεί την ομάδα.",
      "s.sonos.err.notSonos": "Αυτή η διεύθυνση δεν απαντά όπως ένα ηχείο Sonos",
      "s.sonos.err.unreachable": "Δεν είναι δυνατή η σύνδεση με το ηχείο. Είναι αναμμένο και σε αυτό το δίκτυο;"
    }
  },
  "vi": {
    "strings": {
      "s.sonos.enable": "Hiện cả nội dung loa Sonos đang phát",
      "s.sonos.hint": "Dành cho loa Sonos trong mạng nội bộ của bạn. Nhập địa chỉ IP của loa như bộ định tuyến hoặc ứng dụng Sonos hiển thị; với một nhóm, nhập địa chỉ của loa dẫn nhóm. Nội dung phát trên máy tính này được ưu tiên. Các nút của widget không điều khiển Sonos.",
      "s.sonos.ok": "Loa có phản hồi.",
      "s.sonos.err.config": "Nhập tên hoặc địa chỉ của một loa trong mạng nội bộ, không có http://",
      "s.sonos.err.follower": "Loa này đang theo một loa khác trong nhóm. Nhập địa chỉ của loa dẫn nhóm.",
      "s.sonos.err.notSonos": "Địa chỉ này không phản hồi như loa Sonos",
      "s.sonos.err.unreachable": "Không thể kết nối với loa. Loa có đang bật và ở trong mạng này không?"
    }
  },
  "zh": {
    "strings": {
      "s.sonos.enable": "同时显示 Sonos 音箱正在播放的内容",
      "s.sonos.hint": "用于本地网络中的 Sonos 音箱。请按路由器或 Sonos 应用中显示的内容输入其 IP 地址；如果是群组，请输入主导群组的音箱的地址。本电脑上播放的内容优先显示。小组件的按钮不会控制 Sonos。",
      "s.sonos.ok": "音箱有响应。",
      "s.sonos.err.config": "请输入本地网络中某个音箱的名称或地址，不含 http://",
      "s.sonos.err.follower": "此音箱在群组中跟随另一个音箱。请输入主导群组的音箱的地址。",
      "s.sonos.err.notSonos": "该地址的响应不像 Sonos 音箱",
      "s.sonos.err.unreachable": "无法连接音箱。它是否已开机并在此网络中？"
    }
  },
  "ja": {
    "strings": {
      "s.sonos.enable": "Sonos スピーカーの再生内容も表示する",
      "s.sonos.hint": "ローカルネットワーク上の Sonos スピーカー用です。ルーターまたは Sonos アプリに表示される IP アドレスを入力してください。グループの場合は、グループを主導するスピーカーのアドレスを入力します。このコンピューターで再生中のものが優先されます。ウィジェットのボタンでは Sonos を操作できません。",
      "s.sonos.ok": "スピーカーが応答しました。",
      "s.sonos.err.config": "ローカルネットワーク上のスピーカーの名前またはアドレスを http:// なしで入力してください",
      "s.sonos.err.follower": "このスピーカーはグループ内で別のスピーカーに従っています。グループを主導するスピーカーのアドレスを入力してください。",
      "s.sonos.err.notSonos": "このアドレスの応答は Sonos スピーカーのものではありません",
      "s.sonos.err.unreachable": "スピーカーに接続できません。電源が入っていて、このネットワークにありますか？"
    }
  },
  "ko": {
    "strings": {
      "s.sonos.enable": "Sonos 스피커에서 재생 중인 항목도 표시",
      "s.sonos.hint": "로컬 네트워크에 있는 Sonos 스피커용입니다. 공유기나 Sonos 앱에 표시된 대로 IP 주소를 입력하세요. 그룹이면 그룹을 이끄는 스피커의 주소를 입력하세요. 이 컴퓨터에서 재생 중인 항목이 우선합니다. 위젯의 버튼은 Sonos를 제어하지 않습니다.",
      "s.sonos.ok": "스피커가 응답합니다.",
      "s.sonos.err.config": "로컬 네트워크에 있는 스피커의 이름이나 주소를 http:// 없이 입력하세요",
      "s.sonos.err.follower": "이 스피커는 그룹에서 다른 스피커를 따르고 있습니다. 그룹을 이끄는 스피커의 주소를 입력하세요.",
      "s.sonos.err.notSonos": "이 주소의 응답은 Sonos 스피커와 다릅니다",
      "s.sonos.err.unreachable": "스피커에 연결할 수 없습니다. 켜져 있고 이 네트워크에 있나요?"
    }
  },
  "id": {
    "strings": {
      "s.sonos.enable": "Tampilkan juga yang diputar speaker Sonos",
      "s.sonos.hint": "Untuk speaker Sonos di jaringan lokal Anda. Masukkan alamat IP-nya seperti yang ditampilkan router atau aplikasi Sonos; untuk grup, alamat speaker yang memimpinnya. Yang diputar di komputer ini didahulukan. Tombol widget tidak mengendalikan Sonos.",
      "s.sonos.ok": "Speaker menjawab.",
      "s.sonos.err.config": "Masukkan nama atau alamat speaker di jaringan lokal Anda, tanpa http://",
      "s.sonos.err.follower": "Speaker ini mengikuti speaker lain dalam grup. Masukkan alamat speaker yang memimpin grup.",
      "s.sonos.err.notSonos": "Alamat itu tidak menjawab seperti speaker Sonos",
      "s.sonos.err.unreachable": "Speaker tidak dapat dijangkau. Apakah speaker menyala dan berada di jaringan ini?"
    }
  },
  "th": {
    "strings": {
      "s.sonos.enable": "แสดงสิ่งที่ลำโพง Sonos กำลังเล่นด้วย",
      "s.sonos.hint": "สำหรับลำโพง Sonos ในเครือข่ายภายในของคุณ ป้อนที่อยู่ IP ตามที่เราเตอร์หรือแอป Sonos แสดง หากเป็นกลุ่ม ให้ป้อนที่อยู่ของลำโพงที่นำกลุ่ม สิ่งที่เล่นบนคอมพิวเตอร์เครื่องนี้จะแสดงก่อน ปุ่มของวิดเจ็ตไม่ได้ควบคุม Sonos",
      "s.sonos.ok": "ลำโพงตอบกลับแล้ว",
      "s.sonos.err.config": "ป้อนชื่อหรือที่อยู่ของลำโพงในเครือข่ายภายใน โดยไม่ต้องมี http://",
      "s.sonos.err.follower": "ลำโพงนี้ตามลำโพงอื่นอยู่ในกลุ่ม ป้อนที่อยู่ของลำโพงที่นำกลุ่ม",
      "s.sonos.err.notSonos": "ที่อยู่นี้ไม่ได้ตอบกลับแบบลำโพง Sonos",
      "s.sonos.err.unreachable": "เชื่อมต่อลำโพงไม่ได้ ลำโพงเปิดอยู่และอยู่ในเครือข่ายนี้หรือไม่"
    }
  },
  "uk": {
    "strings": {
      "s.sonos.enable": "Показувати й те, що грає на колонці Sonos",
      "s.sonos.hint": "Для колонки Sonos у вашій локальній мережі. Введіть її IP-адресу, як її показує роутер або застосунок Sonos; для групи — адресу колонки, яка її веде. Те, що грає на цьому комп'ютері, показується першим. Кнопки віджета не керують Sonos.",
      "s.sonos.ok": "Колонка відповідає.",
      "s.sonos.err.config": "Введіть ім'я або адресу колонки у локальній мережі, без http://",
      "s.sonos.err.follower": "Ця колонка слідує за іншою в групі. Введіть адресу колонки, яка веде групу.",
      "s.sonos.err.notSonos": "Ця адреса відповідає не як колонка Sonos",
      "s.sonos.err.unreachable": "Колонка недоступна. Вона увімкнена й у цій мережі?"
    }
  },
  "hi": {
    "strings": {
      "s.sonos.enable": "Sonos स्पीकर पर जो चल रहा है वह भी दिखाएँ",
      "s.sonos.hint": "आपके स्थानीय नेटवर्क पर मौजूद Sonos स्पीकर के लिए। उसका IP पता वैसे ही दर्ज करें जैसे राउटर या Sonos ऐप दिखाता है; समूह के लिए उस स्पीकर का पता दर्ज करें जो समूह का नेतृत्व करता है। इस कंप्यूटर पर जो चल रहा है वह पहले दिखता है। विजेट के बटन Sonos को नियंत्रित नहीं करते।",
      "s.sonos.ok": "स्पीकर जवाब दे रहा है।",
      "s.sonos.err.config": "अपने स्थानीय नेटवर्क के किसी स्पीकर का नाम या पता http:// के बिना दर्ज करें",
      "s.sonos.err.follower": "यह स्पीकर समूह में किसी दूसरे स्पीकर का अनुसरण कर रहा है। समूह का नेतृत्व करने वाले स्पीकर का पता दर्ज करें।",
      "s.sonos.err.notSonos": "यह पता Sonos स्पीकर की तरह जवाब नहीं देता",
      "s.sonos.err.unreachable": "स्पीकर से संपर्क नहीं हो पा रहा। क्या वह चालू है और इसी नेटवर्क पर है?"
    }
  },
  "cs": {
    "strings": {
      "s.sonos.enable": "Zobrazovat i to, co přehrává reproduktor Sonos",
      "s.sonos.hint": "Pro reproduktor Sonos ve vaší místní síti. Zadejte jeho IP adresu, jak ji ukazuje router nebo aplikace Sonos; u skupiny adresu reproduktoru, který ji vede. To, co hraje na tomto počítači, má přednost. Tlačítka widgetu Sonos neovládají.",
      "s.sonos.ok": "Reproduktor odpovídá.",
      "s.sonos.err.config": "Zadejte název nebo adresu reproduktoru v místní síti, bez http://",
      "s.sonos.err.follower": "Tento reproduktor ve skupině následuje jiný. Zadejte adresu reproduktoru, který skupinu vede.",
      "s.sonos.err.notSonos": "Tato adresa neodpovídá jako reproduktor Sonos",
      "s.sonos.err.unreachable": "Reproduktor není dostupný. Je zapnutý a v této síti?"
    }
  },
  "ar": {
    "strings": {
      "s.sonos.enable": "عرض ما يشغّله مكبر صوت Sonos أيضًا",
      "s.sonos.hint": "لمكبر صوت Sonos على شبكتك المحلية. أدخل عنوان IP الخاص به كما يعرضه جهاز التوجيه أو تطبيق Sonos؛ وللمجموعة أدخل عنوان المكبر الذي يقودها. ما يُشغَّل على هذا الكمبيوتر يأتي أولًا. أزرار الأداة لا تتحكم في Sonos.",
      "s.sonos.ok": "مكبر الصوت يستجيب.",
      "s.sonos.err.config": "أدخل اسم أو عنوان مكبر صوت على شبكتك المحلية، بدون http://",
      "s.sonos.err.follower": "مكبر الصوت هذا يتبع مكبرًا آخر في مجموعة. أدخل عنوان المكبر الذي يقود المجموعة.",
      "s.sonos.err.notSonos": "هذا العنوان لا يستجيب مثل مكبر صوت Sonos",
      "s.sonos.err.unreachable": "يتعذر الوصول إلى مكبر الصوت. هل هو قيد التشغيل وعلى هذه الشبكة؟"
    }
  },
  "zh-Hant": {
    "strings": {
      "s.sonos.enable": "同時顯示 Sonos 喇叭正在播放的內容",
      "s.sonos.hint": "適用於區域網路中的 Sonos 喇叭。請依路由器或 Sonos 應用程式顯示的內容輸入其 IP 位址；若為群組，請輸入主導群組的喇叭的位址。這部電腦上播放的內容優先顯示。小工具的按鈕不會控制 Sonos。",
      "s.sonos.ok": "喇叭有回應。",
      "s.sonos.err.config": "請輸入區域網路中某個喇叭的名稱或位址，不含 http://",
      "s.sonos.err.follower": "此喇叭在群組中跟隨另一個喇叭。請輸入主導群組的喇叭的位址。",
      "s.sonos.err.notSonos": "該位址的回應不像 Sonos 喇叭",
      "s.sonos.err.unreachable": "無法連線到喇叭。它是否已開機並在此網路中？"
    }
  },
  "fa": {
    "strings": {
      "s.sonos.enable": "نمایش آنچه بلندگوی Sonos پخش می‌کند",
      "s.sonos.hint": "برای یک بلندگوی Sonos در شبکهٔ محلی شما. نشانی IP آن را همان‌طور که روتر یا برنامهٔ Sonos نشان می‌دهد وارد کنید؛ برای گروه، نشانی بلندگویی را که گروه را هدایت می‌کند. آنچه روی این رایانه پخش می‌شود اولویت دارد. دکمه‌های ابزارک Sonos را کنترل نمی‌کنند.",
      "s.sonos.ok": "بلندگو پاسخ می‌دهد.",
      "s.sonos.err.config": "نام یا نشانی بلندگویی در شبکهٔ محلی خود را بدون http:// وارد کنید",
      "s.sonos.err.follower": "این بلندگو در یک گروه از بلندگوی دیگری پیروی می‌کند. نشانی بلندگویی را که گروه را هدایت می‌کند وارد کنید.",
      "s.sonos.err.notSonos": "این نشانی مانند بلندگوی Sonos پاسخ نمی‌دهد",
      "s.sonos.err.unreachable": "دسترسی به بلندگو ممکن نیست. آیا روشن و در همین شبکه است؟"
    }
  }
}));
