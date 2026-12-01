# REPO-Mods

[R.E.P.O.](https://store.steampowered.com/app/3241660/REPO/) 用の BepInEx 5 プラグイン(MOD)集です。
どれも**ホストだけが入れれば、MOD を入れていない参加者にも効く**ように作っています(LoadProgress を除く)。

> **English:** A collection of BepInEx 5 plugins for R.E.P.O. Most of them work when only the host installs them.
> - **FloorRoles** – pick a role (Carrier / Fighter / Special) in the truck before each level for stat rewards and role traits; per-player shop budgets and shop duels.
> - **MonsterTweaks** – heavy behaviour buffs for 27 monsters, plus per-monster stun immunity and move speed for all 31.
> - **DroneTweaks** – brings removed drones and orbs back to the shop and gives them new effects (revive, invincibility, valuable repair, item conversion).
> - **AIMonsters** – an Azure OpenAI model directs Robe, Loom and Cleanup Crew once they spot a player; break a big monster orb while holding it to summon a chatty ally Robe.
> - **LoadProgress** – shows every player's loading progress, tracks late joiners (the host re-sends map data when they get stuck), recovers your own load when it stalls at the map stage, and can log what happens in rooms you join.
> - **ArenaGrandPrix** – an Arena Race / Disposal Arena tournament: the host starts it with `/rg`, races and battles (alternating, races only, or battles only) award points shown in the truck, then the top scorers fight for the crown.
> - **ArenaTweaks** – experimental arena tweaks: race items (pick up from item boxes, use with the horn: grenade, speed up, shield, gravity, a barrel-throwing Rugrat, a beam-firing clown, extra life, boost jump, photon blaster, clown summon), host horn to start the countdown, a stationary clown enemy on the race track, extra lives with countdown revives, and Disposal Arena item tuning.
> - **HideAndSeek** – hide-and-seek: the host types `/h`, one or more seekers are picked in the truck, and hiders are invisible to seekers (only the seekers' PCs are told they died). Seekers see them as small valuables that swap now and then. Seekers get boosts and weapons and are teleported around the map. Enemies are released one per completed extraction. Quotas scale with the player count and rise per extraction. Revives and grab beams are hidden from seekers, and dropped gear is kept. Hiders win by getting back to the truck after the last extraction. Host-only, experimental.
> - **ArenaRaceFixes** – fixes REPO_JP's ArenaRaceMultiplayerSpawnFix and ArenaRaceCosmeticBoxTrap after the November 2026 game update, and lines racers up on the track below the start box so large lobbies can start.
>
> Documentation is in Japanese. MIT licensed. Not on Thunderstore.

> **開発中です。** ゲーム内でまだ確かめていない機能があります(各 MOD の説明書の「動作確認」に書いています)。おかしな動きを見つけたら [Issues](https://github.com/26G2116/R.E.P.O.-Mods/issues) で教えてください。

## MOD の一覧
| MOD | 版 | 内容 | 入れる人 |
|---|---|---|---|
| [**FloorRoles**](FloorRoles/Package/README.md) | 0.5.8 | 試作：レベルごとに役職を選ぶ。ショップの所持金を個人ごとに分ける | ホストだけ |
| [**MonsterTweaks**](MonsterTweaks/Package/README.md) | 0.10.8 | モンスター 27 体を個別に強化する。全モンスター共通の「スタン無効」「移動速度倍率」「出現させる」 | ホストだけ |
| [**DroneTweaks**](DroneTweaks/Package/README.md) | 0.5.3 | 削除されたドローン・オーブを店に戻し、新しい効果をつける | ホストだけ |
| [**AIMonsters**](AIMonsters/Package/README.md) | 0.9.0 | Azure OpenAI の AI にローブ・ルーム・クリーンアップクルーを動かさせる。話せる味方のローブを呼べる | ホストだけ |
| [**LoadProgress**](LoadProgress/Package/README.md) | 0.4.3 | ロードと途中参加の読み込みの進み具合を表示する。止まった途中参加の人にマップを送り直す。自分の読み込みがマップで止まったら立て直す。入った部屋の様子をログに残す | 見たい人(送り直しはホスト) |
| [**ArenaGrandPrix**](ArenaGrandPrix/Package/README.md) | 0.2.0 | レースとバトルロワイヤルで遊ぶ大会(交互・レースだけ・バトルだけ)。順位でポイントをつけ、最後に決勝。トラックで次のレースの環境を抽選 | ホストだけ |
| [**ArenaTweaks**](ArenaTweaks/Package/README.md) | 0.3.1 | 実験版: レースのアイテム(ボックスで拾ってクラクションで使う)・ホストのクラクションでスタート・クラウン・残機で復活・バトルロワイヤルのアイテムを調整 | ホストだけ |
| [**HideAndSeek**](HideAndSeek/Package/README.md) | 0.2.8 | 試作: 隠れ鬼。トラックで鬼(人数は設定)を選び、逃げる人は鬼の画面では見えず、ときどき変わる貴重品に見える。鬼は強化と武器を持ち、ときどきランダムな場所へ飛ばされる。敵は納品所ごとに解き放つ。納品してトラックに戻れば逃げる人の勝ち | ホストだけ |
| [**ArenaRaceFixes**](ArenaRaceFixes/Package/README.md) | 0.3.1 | 11 月 5 日の更新で壊れた REPO_JP さんのアリーナレース用 MOD 2 つを直す。レースのスタートを箱の下のコースの上に並べる | ホストだけ |
| [Translation](Translation/README.md) | — | ほかの作者の MOD の英語を日本語にする翻訳表(XUnity.AutoTranslator 用) | 使いたい人 |

MOD の名前をクリックすると、それぞれの説明書を開けます。

### FloorRoles(階層毎選択型役職)
- ショップのあとのトラックで、ロールオーブをインベントリのどのスロットに入れるかで役職(運搬・戦闘・特殊)を選ぶ
- 出発時のダイスで、役職ごとのステータス(Stamina、Health、Extra Jump など)が 1〜3 個もらえる
- 次のレベルでは役職の特性が使える
  - 運搬「引っ越し用運搬ロボ」: 貴重品の衝撃を 1/2 で無効にする。貴重品を金袋に変える
  - 戦闘「避雷針」: 武器を掲げてチャージすると、次の攻撃が 2 回当たる
  - 特殊「ギャンブラー」: チャットの `/r` のダイスで、回復・お金・自爆が起きる
- 役職を選ばなかったときは、前の役職を引き継ぐ
- トラックのモニターに、報酬の一覧と役職特性の説明をページで出す(チャットの `/s` で切り替え)
- ショップでは、チームのお金を人数分の金袋に分け、各自の所持金で買い物をする。同じ商品を取り合うと決闘になる

### MonsterTweaks
- エルサ・APEX プレデター・ローブ・クリーンアップクルー・リーパーなど 27 体の行動を強化する(敵ごとに ON / OFF・数値を設定できる)
- できるだけゲーム本来の効果(卵の爆発、ロールの杖、無重力の杖、本物の敵の分身など)を使うので、MOD なしの参加者の画面でも自然に見える

**注意**: 強化はかなり強めです。ホストが入れると、参加者は MOD を入れていなくても強化された敵と戦うことになります。
知らない人と遊ぶ部屋で使うときは、先に伝えてください。

### DroneTweaks
- ゲームから削除されたヒーラードローンと 5 種類のオーブを、店に並ぶ候補に戻す(アイテムごとに ON / OFF)
- ヒーラードローンで倒れた人を復活させる。不滅オーブの範囲内のプレイヤーは無敵になる
- フェザーオーブで貴重品の価値を回復する。マグネットオーブで貴重品をアイテムに変える
- ドローン・オーブの店の値段を変えられる

### AIMonsters
- ローブ・ルーム・クリーンアップクルーがプレイヤーを見つけると、Azure OpenAI の AI(既定は `gpt-6-luna`)が狙う相手と動き方(追う・待ち伏せ・回り込み・貴重品を攻撃など)を決める
- ティア 3 の敵のオーブ(大)をつかんだまま割ると、味方のローブが出る。ついてきて敵を攻撃し、チャットで話しかけると返事をする(「ついてきて」「トラックに案内して」「ここで待って」なども聞く)
- 使うには、ホストの PC に Azure OpenAI のエンドポイントと API キーを環境変数で設定する

**注意**: 味方のローブと話すと、近くのチャットの文が Azure に送られます。一緒に遊ぶ人に伝えてください。

### LoadProgress
- レベルの切り替わりで、全員のロードの進み具合を 10 段階で表示する
- レベルの途中で入ってきた人(LateJoinNow などの途中参加 MOD)の読み込みを 7 段階で表示し、止まったら知らせる
- 途中参加の人が「マップ受信」で止まったら、ホストがマップの情報を送り直す
- 自分の読み込みが「マップ受信」で止まったら、自分の PC に届いていた合図でマップを組み立てて先に進める
- 入った部屋の様子(ステージ名・チャット・ホストの MOD の通信)を自分のログに残す

### ArenaGrandPrix(アリーナ大会)
- ホストがチャットに `/rg` と打つと、最初の試合へ移って大会が始まる
- 試合(既定はレース・バトルロワイヤルを交互に 5 回。レースだけ・バトルロワイヤルだけにもできる)ごとに順位でポイントをつけ、トラックのモニターに結果と総合順位を出す
- 最後の試合が終わると、トラックに寄らずに決勝へ。ポイントがいちばん多い人(同点なら全員)だけのバトルロワイヤルで王冠を取り合う(ほかの人は観戦)
- 試合の移動・順位・モニターはゲーム本来の通信で全員に届くので、参加者は MOD なしで遊べる
- 大会の間のトラックは、出発をホストだけにできる(`/rg host`)。次の試合がレースなら、途中経過のあとに次のレースの環境(アイテムボックス増量・障害物増量など)を抽選して見せる

### ArenaTweaks(アリーナ調整・実験版)
- レースのアイテム: コースの大きいヒールオーブに触れるとアイテムをもらい(順位で出やすさが変わる)、クラクション(E)で使う。グレネード・スピードアップ・シールド・グラビティ・ラグラット(頭上からドラム缶を投げる)・クラウン(頭上からビーム)・デフィブリレーター(残機 +1)・ブーストジャンプ・フォトンブラスター(視点の先へ撃つ)・モンスター召喚
- レースのスタート: 全員が乗ったあと、ホストのクラクションでカウントダウンを始める
- レースのコースに置かれる貴重品の代わりに、クラウンを置く(同時に置く数は設定。動かずにビームを撃つ。足場が崩れたら先のコースに置き直す)
- 残機: 倒れてもカウントダウンのあと復活する(バトルロワイヤルは中央のまわりの高いところから落ちてきて 3 秒守られる。レースはトップの人の少し後ろで新しいカートに乗り、速さを合わせてブースト)
- バトルロワイヤルに置かれるアイテムの数・確率と、中央に出る武器の間隔・種類を変える
- 一人で試すための設定(一人でもバトルロワイヤルの床を残す)がある

### HideAndSeek(隠れ鬼・試作)
- ホストがチャットに `/h` と打つとトラックへ移り、次の鬼を選んでモニターに出す
  - 鬼の人数は設定で変えられる
  - `/h oni 名前1、名前2` で指名、`/h lv 番号` で次のレベルの番号、`/h stop` でやめる
- レベルが始まると、次のことが起こる
  - 鬼の PC にだけ逃げる人が「倒れた」という合図を送って、鬼の画面から逃げる人を消す
  - 逃げる人をトラックから離れたばらばらの場所へ飛ばす
  - 全員の体力を満タンにし、逃げる人の最大体力は 50 にする
- 鬼の画面では、逃げる人の足元(地面)に小さな貴重品がついて行く
  - 貴重品はときどき別の物に変わる
  - 鬼がつかむと、その逃げる人は転ぶ
  - 鬼が本物の貴重品をつかむと、アップスクリームのように吹っ飛ぶ
- 鬼は強化され、銃・フォトンブラスター・グレネードを持ち、敵に見つからない。最初の 20 秒はトラックから出られず、そのあとはときどきランダムな場所へ飛ばされる
- 敵は強い敵だけで、納品所が 1 か所終わるごとに解き放つ
- 納品額
  - 人数に合わせて減る
  - 後の納品所ほど多い(合計は同じ)
  - 逃げる人は納品所に 5 秒いると倒れる
- 勝ち負け: 最後の納品のあと 1 人でもトラックに戻るか、鬼を全員倒せば逃げる人の勝ち。逃げる人が全滅すれば鬼の勝ち
- 逃げる人が生き返っても、鬼の画面には出さない。つかむ線も鬼の画面から消す
- 倒れた人の持ち物は落とさずに預かり、生き返ったら戻す
- どれもホストから送れるゲーム本来の合図なので、参加者は MOD なしで遊べる

### ArenaRaceFixes
- ArenaRaceMultiplayerSpawnFix 4.0.2: 並べ直しの通信を今のゲームの形で送る。スタートの箱は大人数が入らないので、箱の下のコースの上に、元の MOD の横の人数ずつ並べる
- ArenaRaceCosmeticBoxTrap 4.0.0: コスメボックスに触れたら爆発するようにする

## 一緒に使う MOD
| MOD | 組み合わせたときの動き |
|---|---|
| [REPOConfig](https://thunderstore.io/c/repo/p/REPOModding/REPOConfig/) | ゲーム中に設定を変えられる(MonsterTweaks はすぐ反映) |
| LateJoinNow などの途中参加 MOD | HideAndSeek は、途中で入った人の画面から逃げる人の見た目の貴重品を消し、入り直した逃げる人・鬼の画面では隠し直す(途中で入った人は次のレベルから加わる)。AIMonsters は、途中参加の人の読み込み中は味方のローブを隠す(読み込みが終わらない問題の対策)。LoadProgress は読み込みの進み具合を表示し、止まったらマップを送り直す。LateJoinNow が新しいレベルのパーツの合図を前のレベルの分と取り違えて捨て、参加者の PC が「マップ受信」で止まるのも防ぐ(0.4.3) |
| ArenaGrandPrix + ArenaTweaks | 残機で復活した人は、最後に倒れた時刻で順位がつく。決勝で観戦になった人は復活しない。トラックで抽選した次のレースの環境が、次のレースで効く |
| ArenaGrandPrix / ArenaTweaks + REPO_JP さんのアリーナレース用 MOD | ArenaRaceMultiplayerSpawnFix と ArenaRaceCosmeticBoxTrap は今のゲームでは壊れているので、ArenaRaceFixes も入れる。ArenaRaceSpeedBoost はそのまま使える |
| MonsterTweaks + AIMonsters | AI が動かしている敵は、MonsterTweaks の行動の強化を止める(速さ・視界の強化はそのまま)。ヒドゥンは味方のローブの所へは運ばない |

## 導入方法(遊ぶ人向け)
Releases はまだありません。zip は下の「ビルド」で作ります。

1. MOD マネージャー([Gale](https://github.com/Kesomannen/gale) または r2modman)で R.E.P.O. のプロファイルを作る
2. MOD マネージャーの「ローカル MOD のインポート」で、MOD の zip(`shunm-<MOD名>-<版>.zip`)を取り込む
3. そのプロファイルでゲームを起動する

- 設定ファイルは `BepInEx\config\shunm.<MOD名>.cfg` です。MOD マネージャーの設定画面からも変えられます。
- [REPOConfig](https://thunderstore.io/c/repo/p/REPOModding/REPOConfig/) を入れると、ゲーム中に設定を変えられます。

## ビルド(開発する人向け)
必要なもの: .NET SDK(`dotnet build` が使えること)、R.E.P.O. 本体、BepInEx を入れた Gale のプロファイル。

1. 各 `.csproj` の `GameDir`(ゲームのフォルダ)と `ProfileDir`(Gale のプロファイル)を自分の環境に合わせる
   (`dotnet build -p:GameDir=...` のように指定してもよい)
2. **Release** でビルドする → `dist\shunm-<MOD名>-<版>.zip` ができる。Gale の「ローカル MOD のインポート」で取り込む
3. 開発中は **Debug** でビルドする。Gale が取り込んだ MOD フォルダの DLL が自動で上書きされる
   - Gale で OFF にしているときや、まだ取り込んでいないときはコピーしない
   - ゲームを起動したままだと DLL のコピーに失敗するので、ビルド前にゲームを閉じる
4. ログ: `%APPDATA%\com.kesomannen.gale\repo\profiles\<プロファイル名>\BepInEx\LogOutput.log`

ゲームの DLL(Assembly-CSharp など)はゲームのフォルダから参照するだけで、このリポジトリには含めていません。
非公開のメンバーには BepInEx.AssemblyPublicizer でアクセスしています。

### Windows の「スマート アプリ コントロール」でビルドが止まるとき
`PublicizeTask` が「アプリケーション制御ポリシーによってこのファイルがブロックされました」で失敗する場合は、
一度ふつうにビルドできたあとなら、次のように前回作った公開化済みの DLL を使ってビルドできます。

```
dotnet build -c Release -p:UseCachedPublicized=true
```

ゲームがアップデートされたあとは古い DLL のままになるので、この方法は使わないでください。

### フォルダ構成
| フォルダ | 内容 |
|---|---|
| `FloorRoles/` | 役職を選ぶ MOD |
| `MonsterTweaks/` | モンスターを強化する MOD(`Enemies/` に敵ごとの処理。開発の記録: [Docs/monster_tweaks.md](Docs/monster_tweaks.md)) |
| `DroneTweaks/` | ドローン・オーブを変える MOD |
| `AIMonsters/` | Azure OpenAI の AI に敵を動かさせる MOD(仕様: [Docs/ai_monsters.md](Docs/ai_monsters.md)) |
| `LoadProgress/` | ロードと途中参加の進み具合を表示する MOD(仕組み: [Docs/loading_flow.md](Docs/loading_flow.md)) |
| `ArenaGrandPrix/` | アリーナ大会の MOD |
| `ArenaTweaks/` | アリーナ調整(実験版)の MOD |
| `ArenaRaceFixes/` | REPO_JP さんのアリーナレース用 MOD の修正 |
| `HideAndSeek/` | 隠れ鬼の MOD |
| `RepoModTemplate/` | 新しい MOD を作るときのひな形(起動ログ・設定・Harmony パッチのサンプル) |
| `Translation/` | 日本語化の翻訳表 |
| `Tools/` | MOD の設定項目や英語の文を抜き出すスクリプト、上のビルド用の設定 |

各 MOD の `Package/` には、zip に入れる説明書(README.md)とアイコンがあります。

### 新しい MOD を作るとき
`RepoModTemplate` をコピーして、次の名前を変えます。
- `.csproj` のファイル名と `AssemblyName` / `RootNamespace`
- `Plugin.cs` の `PluginGuid` / `PluginName` / namespace

## ライセンス
[MIT License](LICENSE) です。自由に使用・改変・再配布できます(著作権表示とライセンス文は残してください)。

- R.E.P.O. は semiwork の作品です。この MOD 集は非公式のファンメイドで、semiwork とは関係ありません。
  ゲームのファイル(DLL・画像・音・モデル)は含んでいません。
- `Translation/` の翻訳表の原文(英語)は、それぞれの MOD の作者のものです。
