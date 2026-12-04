namespace SolastaUnfinishedBusiness.Interfaces;

// An IModifyWeaponAttackMode that runs after every other one on the same attack mode, so it sees the attack mode
// with all their changes made, such as the reach added by IncreaseWeaponReach. The two places that run these
// modifiers (RulesetCharacterHeroPatcher, RefreshAttackMode; RulesetCharacterMonsterPatcher, RefreshAttackModes)
// order them with a stable sort that puts these last and keeps every other order unchanged.
public interface IModifyWeaponAttackModeLast : IModifyWeaponAttackMode
{
}
