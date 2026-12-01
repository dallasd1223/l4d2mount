using Sandbox.Npcs.Layers;

namespace Source1.L4d2.Prefabs;

[Library]
public static class Npcs
{
	/// <summary>
	/// The common infected body models, base game, DLC and the Left 4 Dead campaigns. The uncommon infected (CEDA, clowns,
	/// mudmen, riot police, road crew, fallen survivors and Jimmy Gibbs) have rules of their own and are left out, as is
	/// common_female_tanktop_jeans_swamp, whose body texture the game never shipped.
	/// </summary>
	static readonly string[] CommonModels =
	[
		"common_female01", "common_female01_suit", "common_female_baggagehandler_01", "common_female_formal", "common_female_nurse01",
		"common_female_rural01", "common_female_tanktop_jeans", "common_female_tanktop_jeans_rain",
		"common_female_tshirt_skirt", "common_female_tshirt_skirt_swamp",
		"common_male01", "common_male02", "common_male_baggagehandler_01", "common_male_baggagehandler_02", "common_male_biker",
		"common_male_dressshirt_jeans", "common_male_formal", "common_male_parachutist", "common_male_pilot", "common_male_polo_jeans",
		"common_male_rural01", "common_male_suit", "common_male_tanktop_jeans", "common_male_tanktop_jeans_rain",
		"common_male_tanktop_jeans_swamp", "common_male_tanktop_overalls", "common_male_tanktop_overalls_rain",
		"common_male_tanktop_overalls_swamp", "common_male_tshirt_cargos", "common_male_tshirt_cargos_swamp",
		"common_military_male01", "common_patient_male01", "common_patient_male01_l4d2", "common_police_male01",
		"common_surgeon_male01", "common_tsaagent_male01", "common_worker_male01"
	];

	static string Model( string name ) => $"models/infected/{name}.mdl";

	[Entities.Definitions]
	public static IEnumerable<EntityDefinition> All()
	{
		yield return new( "l4d2", EntityKind.Npc, "common_infected", "Common Infected", Model( "common_male_tshirt_cargos" ), "Idle_Neutral_01" )
		{
			// Its sequences are in the shared anim_common models, which the icon renderer can't play.
			BakePreviewPose = true,
			Build = p =>
			{
				var npc = p.Npc<CreatureNpc>();
				// The infected's hull: 26 wide and 72 tall, as the survivors'.
				p.Navigation( radius: 13, height: 72 );
				// The spawn menu icon: head and shoulders of the preview pose, the face turned a little from the camera. The head bone
				// sits at the base of the skull, here at (-0.3, -4.8, 62) in Idle_Neutral_01.
				var head = new Vector3( -0.3f, -4.8f, 56 );
				var eye = head + Rotation.FromYaw( -10 ).Forward * 48 + Vector3.Up * 3;
				var thumbnail = new GameObject( p.Root, true, "Thumbnail camera" );
				thumbnail.LocalPosition = eye;
				thumbnail.LocalRotation = Rotation.LookAt( head - eye );
				thumbnail.AddComponent<ThumbnailCamera>().FieldOfView = 30;
				var senses = p.Root.GetComponent<SensesLayer>( true );
				senses.SightRange = CommonInfected.SightRange;
				senses.HearingRange = CommonInfected.HearRunnerRange;

				npc.Health = CommonInfected.Health;
				npc.Idle = "Idle_Neutral_01";
				npc.Move = "Walk_Neutral_01";
				npc.Attack = "Melee_Moving01";
				// Without its own ground speed the run is 1.6 times this pace: z_speed.
				npc.MoveSpeed = CommonInfected.RunSpeed / 1.6f;
				npc.AttackDamage = CommonInfected.ClawDamage;
				npc.AttackInterval = CommonInfected.AttackInterval;
				npc.AttackRange = CommonInfected.AttackRange;
				npc.MeleeRange = CommonInfected.AttackRange;
				npc.AttackHeight = 48;
				npc.AttackMovementScale = CommonInfected.AttackMovementPenalty;
				// CommonInfected speaks the Zombie.* lines itself, each infected on its own; the shared squad voice stays silent.
				npc.Voice = null;
				// Gunfire draws it, and a survivor running near is heard as well as seen.
				npc.HearGunfireRange = CommonInfected.HearGunfireRange;
				npc.HearRunnerRange = CommonInfected.HearRunnerRange;
				npc.PursuesLastKnown = true;
				npc.TargetsNearest = true;
				// Sided with no one: players and every other faction's NPCs are prey; set it to "player" or another to spare them.
				npc.OwnFaction = CommonInfected.Faction;
				npc.AcquireNearRange = CommonInfected.AcquireNearRange;
				npc.AcquireFarRange = CommonInfected.AcquireFarRange;
				npc.AcquireFarTime = CommonInfected.AcquireFarTime;
				npc.EyeHeight = 64;

				var colours = p.Root.AddComponent<InfectedVariant>();
				colours.Renderer = p.Renderer;
				var infected = p.Root.AddComponent<CommonInfected>();
				// Shoved off a ledge, it falls limp and gets up where it lands.
				p.Root.AddComponent<Knockdown>().Renderer = p.Renderer;
				// Gore: wounds cut into the body, parts thrown off; see InfectedWounds.
				var wounds = p.Root.AddComponent<InfectedWounds>();
				wounds.Body = p.Renderer;
				wounds.MountName = "l4d2";
				infected.ModelChoices = [.. CommonModels.Select( Model )];
				p.Box( 26, 72 );
			}
		};
	}
}
