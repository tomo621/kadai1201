using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.VFX;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

// マジック・エフェクト・アリーナ（個人制作4「魔法 / エフェクトアクション」）
// 空のシーンで再生するだけで、ステージ・プレイヤー・敵・エフェクトを全部作って遊べる
//
// 魔法は3種類。どれもパーティクル（ParticleSystem）をスクリプトで組み立てて出している
// ・火球（J / 左クリック）：炎の尾を引いて飛び、当たると爆発＋衝撃波の輪＋光
// ・氷結（K / 右クリック）：自分のまわりに氷のかけらを飛ばし、近くの敵を凍らせる
// ・雷撃（スペース / L）：一番近い敵に空から雷を落とす。画面が光って揺れ、一瞬止まる（ヒットストップ）
//
// VFX Graph：Assets/Resources に「MagicAura」という VFX Graph を置くと、
// プレイヤーのまわりのオーラと、氷結・雷撃が当たった場所の追加エフェクトに使う
// （置いていなくてもゲームは動く）
public class MagicEffectAction : MonoBehaviour
{
	// ===== 調整用の数値 =====
	const float TimeLimit = 60f;
	const int PlayerMaxHp = 5;
	const float PlayerSpeed = 7f;
	const float ArenaHalf = 14f;
	const float FireCooldown = 0.25f;
	const float IceCooldown = 2.5f;
	const float ThunderCooldown = 4f;
	const float FireSpeed = 18f;
	const float IceRadius = 5f;

	static readonly Color FireColorA = new Color(1f, 0.85f, 0.3f);
	static readonly Color FireColorB = new Color(1f, 0.25f, 0.05f);
	static readonly Color IceColorA = new Color(0.85f, 0.97f, 1f);
	static readonly Color IceColorB = new Color(0.3f, 0.7f, 1f);
	static readonly Color ThunderColorA = new Color(1f, 1f, 0.85f);
	static readonly Color ThunderColorB = new Color(0.6f, 0.55f, 1f);
	static readonly Color SlimeColor = new Color(0.35f, 0.9f, 0.45f);
	static readonly Color FrozenColor = new Color(0.55f, 0.85f, 1f);

	class Enemy
	{
		public Transform t;
		public Renderer r;
		public int hp;
		public float frozen, flash, bob;
	}

	class Fireball
	{
		public Transform t;
		public Vector3 dir;
		public float life;
	}

	class Popup
	{
		public Vector3 pos;
		public string text;
		public float time;
		public Color color;
	}

	// ===== 状態 =====
	GameObject world;
	Transform player;
	Renderer playerRenderer;
	Vector3 aimDir = Vector3.forward;
	int playerHp, score, combo;
	float timeLeft, invincible, spawnTimer, comboTimer;
	float fireCd, iceCd, thunderCd;
	bool gameOver;
	readonly List<Enemy> enemies = new List<Enemy>();
	readonly List<Fireball> fireballs = new List<Fireball>();
	readonly List<Popup> popups = new List<Popup>();

	// 演出
	Camera cam;
	float shakePower;
	float flashAlpha;
	Color flashColor = Color.white;
	string banner = "";
	float bannerTimer;

	Material particleMaterial, lineMaterial;
	VisualEffectAsset vfxAsset; // VFX Graph で作ったエフェクト（Resources/MagicAura）
	Texture2D softDot;
	GUIStyle bigStyle, midStyle, smallStyle, popupStyle;

	static MagicEffectAction instance;

	// シーンに何も置かなくても、再生したら自動でこのスクリプトを動かす
	[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
	static void AutoStart()
	{
		if (instance == null)
		{
			new GameObject("MagicEffectAction").AddComponent<MagicEffectAction>();
		}
	}

	void Awake()
	{
		instance = this;
	}

	void Start()
	{
		cam = Camera.main;
		if (cam == null)
		{
			cam = new GameObject("Main Camera").AddComponent<Camera>();
			cam.tag = "MainCamera";
			cam.gameObject.AddComponent<AudioListener>();
		}
		cam.clearFlags = CameraClearFlags.SolidColor;
		cam.backgroundColor = new Color(0.03f, 0.02f, 0.07f);
		cam.fieldOfView = 50f;

		// 暗めのステージにして、魔法の光を目立たせる
		RenderSettings.ambientLight = new Color(0.25f, 0.22f, 0.35f);
		foreach (Light l in FindObjectsByType<Light>(FindObjectsSortMode.None))
		{
			if (l.type == LightType.Directional) { l.intensity = 0.5f; }
		}

		// パーティクル用の、ふちがぼやけた白い丸
		softDot = MakeSoftDot(64);
		particleMaterial = new Material(Shader.Find("Sprites/Default")) { mainTexture = softDot };
		lineMaterial = new Material(Shader.Find("Sprites/Default"));

		// VFX Graph のエフェクトを読み込む（Assets/Resources/MagicAura.vfx）
		vfxAsset = Resources.Load<VisualEffectAsset>("MagicAura");

		Restart();
	}

	void Restart()
	{
		StopAllCoroutines();
		Time.timeScale = 1f;
		if (world != null) { Destroy(world); }
		world = new GameObject("World");
		enemies.Clear();
		fireballs.Clear();
		popups.Clear();
		playerHp = PlayerMaxHp;
		score = 0;
		combo = 0;
		timeLeft = TimeLimit;
		invincible = 0f;
		spawnTimer = 1f;
		fireCd = iceCd = thunderCd = 0f;
		gameOver = false;
		shakePower = 0f;
		flashAlpha = 0f;
		BuildStage();
		ShowBanner("MAGIC EFFECT ARENA", 2.5f);
	}

	// ===== ステージ =====

	void BuildStage()
	{
		MakePrimitive(PrimitiveType.Cube, "Floor", new Vector3(0f, -0.5f, 0f), new Vector3(ArenaHalf * 2f + 2f, 1f, ArenaHalf * 2f + 2f), new Color(0.12f, 0.1f, 0.18f));

		// 床の魔法陣（見た目だけ）
		MakeCircleLine(Vector3.up * 0.02f, 10f, new Color(0.6f, 0.4f, 1f, 0.5f), 0.08f);
		MakeCircleLine(Vector3.up * 0.02f, 7f, new Color(0.6f, 0.4f, 1f, 0.35f), 0.05f);
		MakeCircleLine(Vector3.up * 0.02f, ArenaHalf + 0.5f, new Color(1f, 0.5f, 0.9f, 0.6f), 0.12f);

		// まわりの柱に、ゆらゆら燃える炎をのせる
		for (int i = 0; i < 8; i++)
		{
			float a = i * Mathf.PI * 2f / 8f;
			Vector3 pos = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (ArenaHalf + 0.5f);
			MakePrimitive(PrimitiveType.Cylinder, "Pillar", pos + Vector3.up * 1f, new Vector3(0.8f, 1f, 0.8f), new Color(0.3f, 0.27f, 0.4f));
			GameObject torch = new GameObject("Torch");
			torch.transform.SetParent(world.transform);
			torch.transform.position = pos + Vector3.up * 2.1f;
			MakeLoopingFlame(torch.transform, new Color(0.7f, 0.5f, 1f), new Color(0.4f, 0.2f, 1f), 0.5f);
			Light l = torch.AddComponent<Light>();
			l.type = LightType.Point;
			l.color = new Color(0.6f, 0.4f, 1f);
			l.range = 6f;
			l.intensity = 1.5f;
		}

		// プレイヤー（魔法使い）
		GameObject p = MakePrimitive(PrimitiveType.Capsule, "Player", new Vector3(0f, 1f, 0f), Vector3.one * 0.9f, new Color(0.55f, 0.35f, 1f));
		Destroy(p.GetComponent<Collider>());
		player = p.transform;
		playerRenderer = p.GetComponent<Renderer>();
		GameObject hat = MakePrimitive(PrimitiveType.Cylinder, "Hat", Vector3.zero, Vector3.one, new Color(0.25f, 0.15f, 0.5f));
		Destroy(hat.GetComponent<Collider>());
		hat.transform.SetParent(player, false);
		hat.transform.localPosition = new Vector3(0f, 1.15f, 0f);
		hat.transform.localScale = new Vector3(1.3f, 0.08f, 1.3f);
		GameObject staffTip = MakePrimitive(PrimitiveType.Sphere, "StaffTip", Vector3.zero, Vector3.one, new Color(1f, 0.9f, 0.5f));
		Destroy(staffTip.GetComponent<Collider>());
		staffTip.transform.SetParent(player, false);
		staffTip.transform.localPosition = new Vector3(0.6f, 0.6f, 0.4f);
		staffTip.transform.localScale = Vector3.one * 0.3f;
		MakeLoopingFlame(staffTip.transform, new Color(1f, 0.95f, 0.6f), new Color(1f, 0.6f, 0.2f), 0.15f);

		// VFX Graph：プレイヤーの足元からずっと出続けるオーラ
		if (vfxAsset != null)
		{
			GameObject aura = new GameObject("MagicAura (VFX Graph)");
			aura.transform.SetParent(player, false);
			aura.transform.localPosition = new Vector3(0f, -1f, 0f);
			VisualEffect ve = aura.AddComponent<VisualEffect>();
			ve.visualEffectAsset = vfxAsset;
		}

		cam.transform.position = player.position + new Vector3(0f, 16f, -11f);
		cam.transform.rotation = Quaternion.LookRotation(player.position - cam.transform.position);
	}

	// ===== 毎フレーム =====

	void Update()
	{
		if (RestartPressed())
		{
			Restart();
			return;
		}

		float dt = Time.deltaTime;
		bannerTimer -= Time.unscaledDeltaTime;
		flashAlpha = Mathf.MoveTowards(flashAlpha, 0f, Time.unscaledDeltaTime * 3f);
		UpdatePopups();

		if (!gameOver)
		{
			timeLeft -= dt;
			if (timeLeft <= 0f)
			{
				timeLeft = 0f;
				EndGame("TIME UP");
			}
		}

		UpdatePlayer(dt);
		UpdateFireballs(dt);
		UpdateEnemies(dt);
		UpdateSpawn(dt);
		UpdateCamera();
	}

	void UpdatePlayer(float dt)
	{
		invincible -= dt;
		fireCd -= dt;
		iceCd -= dt;
		thunderCd -= dt;
		comboTimer -= dt;
		if (comboTimer <= 0f) { combo = 0; }

		playerRenderer.enabled = gameOver || invincible <= 0f || Mathf.Repeat(Time.time, 0.12f) < 0.06f;
		if (gameOver) { return; }

		// 移動
		Vector2 input = ReadMove();
		Vector3 move = new Vector3(input.x, 0f, input.y);
		if (move.sqrMagnitude > 1f) { move.Normalize(); }
		Vector3 pos = player.position + move * PlayerSpeed * dt;
		pos.x = Mathf.Clamp(pos.x, -ArenaHalf, ArenaHalf);
		pos.z = Mathf.Clamp(pos.z, -ArenaHalf, ArenaHalf);
		player.position = pos;

		// マウスの方向を向く（マウスを動かしていないときは移動方向）
		Vector3 mouseDir;
		if (MouseAim(out mouseDir)) { aimDir = mouseDir; }
		else if (move.sqrMagnitude > 0.01f) { aimDir = move.normalized; }
		player.rotation = Quaternion.Slerp(player.rotation, Quaternion.LookRotation(aimDir), 20f * dt);

		// 魔法
		if (FirePressed() && fireCd <= 0f) { CastFire(); }
		if (IcePressed() && iceCd <= 0f) { CastIce(); }
		if (ThunderPressed() && thunderCd <= 0f) { CastThunder(); }
	}

	// ===== 魔法 =====

	// 火球：炎の尾を引いて飛ぶ
	void CastFire()
	{
		fireCd = FireCooldown;
		Vector3 start = player.position + aimDir * 0.8f + Vector3.up * 0.3f;

		GameObject go = MakePrimitive(PrimitiveType.Sphere, "Fireball", start, Vector3.one * 0.45f, FireColorA);
		Destroy(go.GetComponent<Collider>());
		MakeLoopingFlame(go.transform, FireColorA, FireColorB, 0.4f);
		Light l = go.AddComponent<Light>();
		l.type = LightType.Point;
		l.color = FireColorB;
		l.range = 5f;
		l.intensity = 2f;

		fireballs.Add(new Fireball { t = go.transform, dir = aimDir, life = 1.2f });
		// 撃った瞬間の小さな火花
		Burst(start, FireColorA, FireColorB, 10, 4f, 0.25f, 0.25f, 0f, 0.1f);
	}

	void UpdateFireballs(float dt)
	{
		for (int i = fireballs.Count - 1; i >= 0; i--)
		{
			Fireball f = fireballs[i];
			f.t.position += f.dir * FireSpeed * dt;
			f.life -= dt;

			Enemy hit = null;
			foreach (Enemy e in enemies)
			{
				if (FlatDistance(e.t.position, f.t.position) < 1f) { hit = e; break; }
			}

			bool outside = Mathf.Abs(f.t.position.x) > ArenaHalf + 1f || Mathf.Abs(f.t.position.z) > ArenaHalf + 1f;
			if (hit != null || f.life <= 0f || outside)
			{
				Explode(f.t.position, hit != null);
				if (hit != null) { Damage(hit, 1, FireColorA); }
				Destroy(f.t.gameObject);
				fireballs.RemoveAt(i);
			}
		}
	}

	// 爆発：火花＋煙＋衝撃波の輪＋一瞬の光
	void Explode(Vector3 pos, bool big)
	{
		Burst(pos, FireColorA, FireColorB, big ? 40 : 15, big ? 9f : 5f, 0.45f, 0.5f, 0.5f, 0.2f);
		Burst(pos, new Color(0.4f, 0.35f, 0.35f, 0.7f), new Color(0.15f, 0.12f, 0.15f, 0f), big ? 12 : 5, 1.5f, 1.2f, 1f, -0.2f, 0.3f);
		StartCoroutine(Shockwave(pos, big ? 3f : 1.5f, FireColorA, 0.3f));
		StartCoroutine(LightFlash(pos, FireColorB, big ? 6f : 3f, 8f, 0.25f));
		if (big) { Shake(0.25f); }
	}

	// 氷結：まわりに氷のかけらを飛ばして、近くの敵を凍らせる
	void CastIce()
	{
		iceCd = IceCooldown;
		Vector3 center = player.position;
		Burst(center + Vector3.up * 0.5f, IceColorA, IceColorB, 70, 12f, 0.35f, 0.5f, 0f, 0.5f, true);
		Burst(center + Vector3.up * 0.2f, Color.white, IceColorB, 30, 2f, 0.8f, 1.2f, -0.3f, IceRadius * 0.8f);
		StartCoroutine(Shockwave(center + Vector3.up * 0.1f, IceRadius, IceColorA, 0.35f));
		StartCoroutine(LightFlash(center + Vector3.up, IceColorB, 6f, 12f, 0.4f));
		Flash(IceColorA, 0.25f);
		Shake(0.2f);
		SpawnVfx(center, 1.2f);

		// 範囲内の敵を凍らせる（凍った敵は動けなくなる）
		for (int i = enemies.Count - 1; i >= 0; i--)
		{
			Enemy e = enemies[i];
			if (FlatDistance(e.t.position, center) < IceRadius)
			{
				e.frozen = 2.5f;
				// 凍った敵の上に氷の結晶を作る
				GameObject crystal = MakePrimitive(PrimitiveType.Cube, "Ice", e.t.position + Vector3.up * 0.3f, new Vector3(1.1f, 1.1f, 1.1f), new Color(0.7f, 0.9f, 1f, 0.6f));
				Destroy(crystal.GetComponent<Collider>());
				crystal.transform.rotation = Quaternion.Euler(45f, 45f, 0f);
				crystal.transform.SetParent(e.t, true);
				Destroy(crystal, 2.5f);
				Damage(e, 1, IceColorA);
			}
		}
	}

	// 雷撃：一番近い敵に、空からギザギザの雷を落とす
	void CastThunder()
	{
		Enemy target = null;
		float best = 999f;
		foreach (Enemy e in enemies)
		{
			float d = FlatDistance(e.t.position, player.position);
			if (d < best) { best = d; target = e; }
		}
		if (target == null) { return; }

		thunderCd = ThunderCooldown;
		Vector3 hitPos = target.t.position;
		StartCoroutine(Lightning(hitPos));
		Burst(hitPos, ThunderColorA, ThunderColorB, 50, 10f, 0.25f, 0.4f, 0.3f, 0.2f);
		StartCoroutine(Shockwave(hitPos + Vector3.up * 0.1f, 3.5f, ThunderColorA, 0.3f));
		StartCoroutine(LightFlash(hitPos + Vector3.up * 2f, ThunderColorB, 10f, 15f, 0.3f));
		Flash(ThunderColorA, 0.7f);
		Shake(0.6f);
		SpawnVfx(hitPos, 1.2f);
		StartCoroutine(HitStop(0.12f));

		// 雷の近くにいる敵もまとめてダメージ
		for (int i = enemies.Count - 1; i >= 0; i--)
		{
			Enemy e = enemies[i];
			if (FlatDistance(e.t.position, hitPos) < 3.5f) { Damage(e, 3, ThunderColorA); }
		}
	}

	IEnumerator Lightning(Vector3 hitPos)
	{
		GameObject go = new GameObject("Lightning");
		go.transform.SetParent(world.transform);
		LineRenderer line = go.AddComponent<LineRenderer>();
		line.material = lineMaterial;
		line.positionCount = 12;
		line.startWidth = 0.35f;
		line.endWidth = 0.15f;
		line.startColor = ThunderColorB;
		line.endColor = ThunderColorA;

		// ギザギザの形を何回か作り直して、雷がチカチカ光るように見せる
		float t = 0f;
		while (t < 0.25f)
		{
			Vector3 top = hitPos + Vector3.up * 14f + new Vector3(Random.Range(-1f, 1f), 0f, Random.Range(-1f, 1f));
			for (int i = 0; i < line.positionCount; i++)
			{
				float k = i / (float)(line.positionCount - 1);
				Vector3 p = Vector3.Lerp(top, hitPos, k);
				if (i != 0 && i != line.positionCount - 1)
				{
					p += new Vector3(Random.Range(-0.6f, 0.6f), 0f, Random.Range(-0.6f, 0.6f));
				}
				line.SetPosition(i, p);
			}
			t += Time.unscaledDeltaTime;
			yield return new WaitForSecondsRealtime(0.04f);
		}
		Destroy(go);
	}

	// ===== 敵 =====

	void UpdateSpawn(float dt)
	{
		if (gameOver) { return; }
		spawnTimer -= dt;
		if (spawnTimer > 0f) { return; }

		// 時間がたつほど、出てくる間隔が短くなる
		float elapsed = TimeLimit - timeLeft;
		spawnTimer = Mathf.Max(0.35f, 1.4f - elapsed * 0.02f);

		float a = Random.Range(0f, Mathf.PI * 2f);
		Vector3 pos = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (ArenaHalf - 0.5f);
		GameObject go = MakePrimitive(PrimitiveType.Sphere, "Slime", pos + Vector3.up * 0.45f, new Vector3(1f, 0.8f, 1f), SlimeColor);
		Destroy(go.GetComponent<Collider>());
		for (int i = -1; i <= 1; i += 2)
		{
			GameObject eye = MakePrimitive(PrimitiveType.Sphere, "Eye", Vector3.zero, Vector3.one, Color.black);
			Destroy(eye.GetComponent<Collider>());
			eye.transform.SetParent(go.transform, false);
			eye.transform.localPosition = new Vector3(i * 0.2f, 0.15f, 0.45f);
			eye.transform.localScale = Vector3.one * 0.15f;
		}
		enemies.Add(new Enemy { t = go.transform, r = go.GetComponent<Renderer>(), hp = 3, bob = Random.value * 10f });
		Burst(pos + Vector3.up * 0.2f, SlimeColor, new Color(0.1f, 0.5f, 0.2f), 12, 2f, 0.3f, 0.5f, 0.5f, 0.4f);
	}

	void UpdateEnemies(float dt)
	{
		for (int i = enemies.Count - 1; i >= 0; i--)
		{
			Enemy e = enemies[i];
			e.flash -= dt;
			e.frozen -= dt;
			e.bob += dt * 8f;

			bool frozen = e.frozen > 0f;
			Color c = frozen ? FrozenColor : SlimeColor;
			if (e.flash > 0f) { c = Color.white; }
			e.r.material.color = c;

			if (!frozen && !gameOver)
			{
				Vector3 to = player.position - e.t.position;
				to.y = 0f;
				if (to.sqrMagnitude > 0.01f)
				{
					e.t.position += to.normalized * 2.6f * dt;
					e.t.rotation = Quaternion.LookRotation(to);
				}
				// ぷよぷよ動く
				float s = Mathf.Sin(e.bob) * 0.1f;
				e.t.localScale = new Vector3(1f + s, 0.8f - s, 1f + s);
			}

			// 凍っている敵はぶつかってもダメージなし
			if (!gameOver && !frozen && FlatDistance(e.t.position, player.position) < 0.9f) { HurtPlayer(e); }
		}
	}

	void Damage(Enemy e, int amount, Color hitColor)
	{
		if (!enemies.Contains(e)) { return; }
		e.hp -= amount;
		e.flash = 0.1f;
		Burst(e.t.position + Vector3.up * 0.3f, Color.white, hitColor, 8, 4f, 0.2f, 0.3f, 0.5f, 0.1f);
		if (e.hp <= 0) { Kill(e); }
	}

	void Kill(Enemy e)
	{
		enemies.Remove(e);
		combo++;
		comboTimer = 2f;
		int points = 100 * Mathf.Min(combo, 10);
		if (!gameOver) { score += points; }
		Vector3 pos = e.t.position;
		Burst(pos + Vector3.up * 0.3f, SlimeColor, new Color(0.1f, 0.4f, 0.15f), 25, 6f, 0.35f, 0.7f, 1.5f, 0.3f);
		popups.Add(new Popup { pos = pos + Vector3.up, text = combo > 1 ? "+" + points + "  " + combo + " COMBO" : "+" + points, time = 0.9f, color = new Color(1f, 0.95f, 0.5f) });
		Destroy(e.t.gameObject);
	}

	void HurtPlayer(Enemy from)
	{
		if (invincible > 0f) { return; }
		playerHp--;
		invincible = 1.2f;
		combo = 0;
		Flash(new Color(1f, 0.2f, 0.2f), 0.4f);
		Shake(0.5f);
		StartCoroutine(HitStop(0.08f));
		Vector3 away = player.position - from.t.position;
		away.y = 0f;
		player.position += away.normalized * 1.5f;
		if (playerHp <= 0) { EndGame("GAME OVER"); }
	}

	void EndGame(string title)
	{
		if (gameOver) { return; }
		gameOver = true;
		ShowBanner(title, 999f);
		// 最後に残った敵をまとめて消し飛ばす演出
		foreach (Enemy e in enemies)
		{
			Burst(e.t.position + Vector3.up * 0.3f, SlimeColor, new Color(0.1f, 0.4f, 0.15f), 15, 5f, 0.3f, 0.6f, 1f, 0.3f);
			Destroy(e.t.gameObject);
		}
		enemies.Clear();
	}

	// ===== 演出の道具 =====

	// パーティクルを一度だけ「ドン」と出す
	void Burst(Vector3 pos, Color colorA, Color colorB, int count, float speed, float size, float life, float gravity, float radius, bool flat = false)
	{
		GameObject go = new GameObject("Burst");
		go.transform.SetParent(world.transform);
		go.transform.position = pos;
		ParticleSystem ps = go.AddComponent<ParticleSystem>();
		ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

		ParticleSystem.MainModule main = ps.main;
		main.duration = 0.1f;
		main.loop = false;
		main.startLifetime = new ParticleSystem.MinMaxCurve(life * 0.6f, life);
		main.startSpeed = new ParticleSystem.MinMaxCurve(speed * 0.4f, speed);
		main.startSize = new ParticleSystem.MinMaxCurve(size * 0.5f, size);
		main.startColor = new ParticleSystem.MinMaxGradient(colorA, colorB);
		main.gravityModifier = gravity;
		main.simulationSpace = ParticleSystemSimulationSpace.World;
		main.maxParticles = count + 10;

		ParticleSystem.EmissionModule emission = ps.emission;
		emission.rateOverTime = 0f;
		emission.SetBursts(new[] { new ParticleSystem.Burst(0f, (short)count) });

		ParticleSystem.ShapeModule shape = ps.shape;
		if (flat)
		{
			// 横に広がる輪の形で飛ばす
			shape.shapeType = ParticleSystemShapeType.Circle;
			shape.rotation = new Vector3(90f, 0f, 0f);
		}
		else
		{
			shape.shapeType = ParticleSystemShapeType.Sphere;
		}
		shape.radius = Mathf.Max(0.01f, radius);

		ApplyFadeAndShrink(ps);
		ps.GetComponent<ParticleSystemRenderer>().material = particleMaterial;
		ps.Play();
		Destroy(go, life + 0.5f);
	}

	// VFX Graph のエフェクトをその場に出して、少ししたら止めて消す
	void SpawnVfx(Vector3 pos, float seconds)
	{
		if (vfxAsset == null) { return; }
		GameObject go = new GameObject("VFX Graph Effect");
		go.transform.SetParent(world.transform);
		go.transform.position = pos;
		VisualEffect ve = go.AddComponent<VisualEffect>();
		ve.visualEffectAsset = vfxAsset;
		StartCoroutine(StopVfx(ve, seconds));
	}

	IEnumerator StopVfx(VisualEffect ve, float seconds)
	{
		yield return new WaitForSecondsRealtime(seconds);
		if (ve == null) { yield break; }
		ve.Stop();                         // 新しく出すのをやめる
		Destroy(ve.gameObject, 2f);        // 出ている粒が消えるのを待ってから消す
	}

	// ずっと燃え続ける炎（火球の尾・たいまつ・杖の先）
	void MakeLoopingFlame(Transform parent, Color colorA, Color colorB, float size)
	{
		GameObject go = new GameObject("Flame");
		go.transform.SetParent(parent, false);
		ParticleSystem ps = go.AddComponent<ParticleSystem>();
		ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

		ParticleSystem.MainModule main = ps.main;
		main.duration = 1f;
		main.loop = true;
		main.startLifetime = new ParticleSystem.MinMaxCurve(0.25f, 0.5f);
		main.startSpeed = new ParticleSystem.MinMaxCurve(0.2f, 0.8f);
		main.startSize = new ParticleSystem.MinMaxCurve(size * 0.6f, size * 1.2f);
		main.startColor = new ParticleSystem.MinMaxGradient(colorA, colorB);
		main.gravityModifier = -0.4f; // 炎なので上にのぼる
		main.simulationSpace = ParticleSystemSimulationSpace.World; // 動くと尾を引く
		main.maxParticles = 200;

		ParticleSystem.EmissionModule emission = ps.emission;
		emission.rateOverTime = 40f;

		ParticleSystem.ShapeModule shape = ps.shape;
		shape.shapeType = ParticleSystemShapeType.Sphere;
		shape.radius = size * 0.3f;

		ApplyFadeAndShrink(ps);
		ps.GetComponent<ParticleSystemRenderer>().material = particleMaterial;
		ps.Play();
	}

	// だんだん透明に、だんだん小さくなるようにする
	void ApplyFadeAndShrink(ParticleSystem ps)
	{
		ParticleSystem.ColorOverLifetimeModule col = ps.colorOverLifetime;
		col.enabled = true;
		Gradient g = new Gradient();
		g.SetKeys(
			new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
			new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0.8f, 0.5f), new GradientAlphaKey(0f, 1f) });
		col.color = new ParticleSystem.MinMaxGradient(g);

		ParticleSystem.SizeOverLifetimeModule sol = ps.sizeOverLifetime;
		sol.enabled = true;
		sol.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 1f, 1f, 0.2f));
	}

	// 地面に広がる衝撃波の輪
	IEnumerator Shockwave(Vector3 pos, float maxRadius, Color color, float time)
	{
		GameObject go = new GameObject("Shockwave");
		go.transform.SetParent(world.transform);
		LineRenderer line = go.AddComponent<LineRenderer>();
		line.material = lineMaterial;
		line.loop = true;
		line.positionCount = 40;
		float t = 0f;
		while (t < time)
		{
			float k = t / time;
			float r = Mathf.Lerp(0.2f, maxRadius, 1f - (1f - k) * (1f - k));
			for (int i = 0; i < line.positionCount; i++)
			{
				float a = i * Mathf.PI * 2f / line.positionCount;
				line.SetPosition(i, pos + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * r);
			}
			Color c = color;
			c.a = 1f - k;
			line.startColor = line.endColor = c;
			line.startWidth = line.endWidth = Mathf.Lerp(0.35f, 0.05f, k);
			t += Time.deltaTime;
			yield return null;
		}
		Destroy(go);
	}

	// 一瞬だけ光るライト
	IEnumerator LightFlash(Vector3 pos, Color color, float intensity, float range, float time)
	{
		GameObject go = new GameObject("FlashLight");
		go.transform.SetParent(world.transform);
		go.transform.position = pos;
		Light l = go.AddComponent<Light>();
		l.type = LightType.Point;
		l.color = color;
		l.range = range;
		float t = 0f;
		while (t < time)
		{
			l.intensity = intensity * (1f - t / time);
			t += Time.unscaledDeltaTime;
			yield return null;
		}
		Destroy(go);
	}

	// ヒットストップ：ほんの一瞬だけ時間を止める
	IEnumerator HitStop(float seconds)
	{
		Time.timeScale = 0.02f;
		yield return new WaitForSecondsRealtime(seconds);
		Time.timeScale = 1f;
	}

	void Shake(float power)
	{
		shakePower = Mathf.Max(shakePower, power);
	}

	void Flash(Color color, float alpha)
	{
		flashColor = color;
		flashAlpha = Mathf.Max(flashAlpha, alpha);
	}

	void UpdateCamera()
	{
		Vector3 target = player.position + new Vector3(0f, 16f, -11f);
		Vector3 basePos = Vector3.Lerp(cam.transform.position, target, 5f * Time.unscaledDeltaTime);
		cam.transform.position = basePos;
		cam.transform.rotation = Quaternion.LookRotation(player.position - target);

		// 画面の揺れ（だんだん弱くなる）
		if (shakePower > 0.001f)
		{
			cam.transform.position += Random.insideUnitSphere * shakePower;
			shakePower = Mathf.MoveTowards(shakePower, 0f, Time.unscaledDeltaTime * 2f);
		}
	}

	void UpdatePopups()
	{
		for (int i = popups.Count - 1; i >= 0; i--)
		{
			popups[i].time -= Time.unscaledDeltaTime;
			popups[i].pos += Vector3.up * Time.unscaledDeltaTime * 1.5f;
			if (popups[i].time <= 0f) { popups.RemoveAt(i); }
		}
	}

	void ShowBanner(string text, float time)
	{
		banner = text;
		bannerTimer = time;
	}

	// ===== 画面の文字 =====

	void OnGUI()
	{
		if (bigStyle == null)
		{
			bigStyle = new GUIStyle(GUI.skin.label) { fontSize = 64, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
			midStyle = new GUIStyle(GUI.skin.label) { fontSize = 28, fontStyle = FontStyle.Bold };
			smallStyle = new GUIStyle(GUI.skin.label) { fontSize = 17, alignment = TextAnchor.MiddleCenter };
			popupStyle = new GUIStyle(GUI.skin.label) { fontSize = 22, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
		}

		float scale = Screen.height / 720f;
		GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
		float w = Screen.width / scale;

		// 画面全体が光る
		if (flashAlpha > 0f)
		{
			Color c = flashColor;
			c.a = flashAlpha;
			GUI.color = c;
			GUI.DrawTexture(new Rect(0, 0, w, 720), Texture2D.whiteTexture);
			GUI.color = Color.white;
		}

		// 体力・スコア・時間
		string hearts = "";
		for (int i = 0; i < PlayerMaxHp; i++) { hearts += i < playerHp ? "♥" : "♡"; }
		midStyle.normal.textColor = new Color(1f, 0.45f, 0.6f);
		GUI.Label(new Rect(24, 16, 300, 40), hearts, midStyle);
		midStyle.normal.textColor = Color.white;
		GUI.Label(new Rect(24, 54, 400, 40), "SCORE  " + score.ToString("N0"), midStyle);
		midStyle.normal.textColor = timeLeft < 10f ? new Color(1f, 0.4f, 0.4f) : Color.white;
		GUI.Label(new Rect(w - 200, 16, 180, 40), "TIME  " + Mathf.CeilToInt(timeLeft), midStyle);
		midStyle.normal.textColor = Color.white;
		if (combo > 1)
		{
			midStyle.normal.textColor = new Color(1f, 0.9f, 0.4f);
			GUI.Label(new Rect(24, 92, 400, 40), combo + " COMBO!", midStyle);
			midStyle.normal.textColor = Color.white;
		}

		// 魔法のクールダウン
		DrawSkill(w / 2f - 270f, "J / 左クリック", "火球", FireColorB, fireCd / FireCooldown);
		DrawSkill(w / 2f - 90f, "K / 右クリック", "氷結", IceColorB, iceCd / IceCooldown);
		DrawSkill(w / 2f + 90f, "スペース / L", "雷撃", ThunderColorB, thunderCd / ThunderCooldown);

		// 得点のポップアップ
		foreach (Popup pop in popups)
		{
			Vector3 p = cam.WorldToScreenPoint(pop.pos);
			if (p.z < 0f) { continue; }
			p.y = Screen.height - p.y;
			p /= scale;
			Color c = pop.color;
			c.a = Mathf.Clamp01(pop.time / 0.4f);
			popupStyle.normal.textColor = c;
			GUI.Label(new Rect(p.x - 120, p.y - 15, 240, 30), pop.text, popupStyle);
		}

		// 大きな文字
		if (bannerTimer > 0f)
		{
			float a = Mathf.Clamp01(bannerTimer * 2f);
			bigStyle.normal.textColor = new Color(0f, 0f, 0f, a * 0.6f);
			GUI.Label(new Rect(4, 244, w, 100), banner, bigStyle);
			bigStyle.normal.textColor = new Color(1f, 0.9f, 1f, a);
			GUI.Label(new Rect(0, 240, w, 100), banner, bigStyle);
		}

		if (gameOver)
		{
			midStyle.alignment = TextAnchor.MiddleCenter;
			GUI.Label(new Rect(0, 340, w, 40), "SCORE  " + score.ToString("N0") + "　　R でもう一回", midStyle);
			midStyle.alignment = TextAnchor.UpperLeft;
		}
		else
		{
			GUI.Label(new Rect(0, 690, w, 26), "WASD/矢印: 移動　マウス: ねらう　R: リトライ　｜　VFX Graph: " + (vfxAsset != null ? "ON" : "OFF（Resources/MagicAura がない）"), smallStyle);
		}
	}

	void DrawSkill(float x, string key, string name, Color color, float cooldown)
	{
		const float size = 180f;
		Rect box = new Rect(x, 600, size - 10f, 70);
		GUI.color = new Color(0f, 0f, 0f, 0.55f);
		GUI.DrawTexture(box, Texture2D.whiteTexture);
		bool ready = cooldown <= 0f;
		Color bar = color;
		bar.a = ready ? 0.9f : 0.35f;
		GUI.color = bar;
		float fill = ready ? 1f : 1f - Mathf.Clamp01(cooldown);
		GUI.DrawTexture(new Rect(box.x, box.yMax - 8, box.width * fill, 8), Texture2D.whiteTexture);
		GUI.color = Color.white;
		midStyle.alignment = TextAnchor.MiddleCenter;
		midStyle.normal.textColor = ready ? Color.white : new Color(1f, 1f, 1f, 0.4f);
		GUI.Label(new Rect(box.x, box.y + 4, box.width, 36), name, midStyle);
		midStyle.normal.textColor = Color.white;
		midStyle.alignment = TextAnchor.UpperLeft;
		smallStyle.normal.textColor = new Color(0.8f, 0.8f, 0.9f);
		GUI.Label(new Rect(box.x, box.y + 36, box.width, 24), key, smallStyle);
	}

	// ===== 共通の道具 =====

	GameObject MakePrimitive(PrimitiveType type, string name, Vector3 pos, Vector3 scale, Color color)
	{
		GameObject go = GameObject.CreatePrimitive(type);
		go.name = name;
		go.transform.SetParent(world.transform);
		go.transform.position = pos;
		go.transform.localScale = scale;
		go.GetComponent<Renderer>().material.color = color;
		return go;
	}

	void MakeCircleLine(Vector3 center, float radius, Color color, float width)
	{
		GameObject go = new GameObject("Circle");
		go.transform.SetParent(world.transform);
		LineRenderer line = go.AddComponent<LineRenderer>();
		line.material = lineMaterial;
		line.loop = true;
		line.positionCount = 64;
		line.startWidth = line.endWidth = width;
		line.startColor = line.endColor = color;
		for (int i = 0; i < line.positionCount; i++)
		{
			float a = i * Mathf.PI * 2f / line.positionCount;
			line.SetPosition(i, center + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * radius);
		}
	}

	static float FlatDistance(Vector3 a, Vector3 b)
	{
		a.y = 0f;
		b.y = 0f;
		return Vector3.Distance(a, b);
	}

	static Texture2D MakeSoftDot(int n)
	{
		Texture2D tex = new Texture2D(n, n, TextureFormat.RGBA32, false);
		Color32[] px = new Color32[n * n];
		float r = n / 2f;
		for (int y = 0; y < n; y++)
		{
			for (int x = 0; x < n; x++)
			{
				float dx = (x + 0.5f - r) / r;
				float dy = (y + 0.5f - r) / r;
				float a = Mathf.Clamp01(1f - Mathf.Sqrt(dx * dx + dy * dy));
				px[y * n + x] = new Color32(255, 255, 255, (byte)(a * a * 255));
			}
		}
		tex.SetPixels32(px);
		tex.Apply();
		tex.wrapMode = TextureWrapMode.Clamp;
		return tex;
	}

	// ===== 入力（新しい Input System と古い Input Manager のどちらでも動く） =====

	Vector2 ReadMove()
	{
		Vector2 v = Vector2.zero;
#if ENABLE_INPUT_SYSTEM
		Keyboard k = Keyboard.current;
		if (k == null) { return v; }
		if (k.aKey.isPressed || k.leftArrowKey.isPressed) { v.x -= 1f; }
		if (k.dKey.isPressed || k.rightArrowKey.isPressed) { v.x += 1f; }
		if (k.sKey.isPressed || k.downArrowKey.isPressed) { v.y -= 1f; }
		if (k.wKey.isPressed || k.upArrowKey.isPressed) { v.y += 1f; }
#else
		if (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow)) { v.x -= 1f; }
		if (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow)) { v.x += 1f; }
		if (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow)) { v.y -= 1f; }
		if (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow)) { v.y += 1f; }
#endif
		return v;
	}

	// マウスが指している地面の方向
	Vector2 lastMouse;
	bool MouseAim(out Vector3 dir)
	{
		dir = Vector3.zero;
#if ENABLE_INPUT_SYSTEM
		if (Mouse.current == null) { return false; }
		Vector2 m = Mouse.current.position.ReadValue();
#else
		Vector2 m = Input.mousePosition;
#endif
		// マウスを動かしていなくて、ボタンも押していないなら、移動方向を優先する
		bool moved = (m - lastMouse).sqrMagnitude > 1f;
		lastMouse = m;
		if (!moved && !FireHeldOrPressed()) { return false; }

		Ray ray = cam.ScreenPointToRay(m);
		Plane ground = new Plane(Vector3.up, Vector3.zero);
		if (!ground.Raycast(ray, out float enter)) { return false; }
		Vector3 to = ray.GetPoint(enter) - player.position;
		to.y = 0f;
		if (to.sqrMagnitude < 0.01f) { return false; }
		dir = to.normalized;
		return true;
	}

	bool FireHeldOrPressed()
	{
#if ENABLE_INPUT_SYSTEM
		return Mouse.current != null && (Mouse.current.leftButton.isPressed || Mouse.current.rightButton.isPressed);
#else
		return Input.GetMouseButton(0) || Input.GetMouseButton(1);
#endif
	}

	bool FirePressed()
	{
#if ENABLE_INPUT_SYSTEM
		bool key = Keyboard.current != null && Keyboard.current.jKey.isPressed;
		bool mouse = Mouse.current != null && Mouse.current.leftButton.isPressed;
		return key || mouse; // 押しっぱなしで連射
#else
		return Input.GetKey(KeyCode.J) || Input.GetMouseButton(0);
#endif
	}

	bool IcePressed()
	{
#if ENABLE_INPUT_SYSTEM
		bool key = Keyboard.current != null && Keyboard.current.kKey.wasPressedThisFrame;
		bool mouse = Mouse.current != null && Mouse.current.rightButton.wasPressedThisFrame;
		return key || mouse;
#else
		return Input.GetKeyDown(KeyCode.K) || Input.GetMouseButtonDown(1);
#endif
	}

	bool ThunderPressed()
	{
#if ENABLE_INPUT_SYSTEM
		Keyboard k = Keyboard.current;
		return k != null && (k.spaceKey.wasPressedThisFrame || k.lKey.wasPressedThisFrame);
#else
		return Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.L);
#endif
	}

	bool RestartPressed()
	{
#if ENABLE_INPUT_SYSTEM
		return Keyboard.current != null && Keyboard.current.rKey.wasPressedThisFrame;
#else
		return Input.GetKeyDown(KeyCode.R);
#endif
	}
}
