# SR5 RCC configuration quotation, v1

Authority: licensed local *Shadowrun Fifth Edition Core Rulebook*, SHA-256 `b6769553a7348286e6396b49e364960c71bba5436412b88c5672e4f522ad52d5`, printed pp. 267, 269–270 (PDF pages 269, 271–272). Inspected locally for this change; no source pages are redistributed.

Minimal rule facts:

- p. 267: sharing counts simultaneously shared autosofts. Sharing plus noise reduction cannot exceed RCC Device Rating. Changing this allocation uses Change Device Mode (p. 163).
- p. 267: an RCC can master at most three times its Device Rating in drones. A drone running local autosofts cannot benefit from RCC autosofts.
- p. 269: duplicate running program types are disallowed; autosofts carry a model or weapon selection where applicable.
- p. 270: shared programs require the drone to be slaved to the RCC and to run no local programs. Shared programs can exceed the drone's ordinary local program limit.

The pre-existing published SR5 rulefact registry supplies table/index authority for rigging, not these behavioral numeric facts. The new versioned interpreter `sr5-rcc-267-269-270/v1` follows the existing Core source-bound policy pattern (compare `SessionPlayVehiclePolicySource5400`). It is projected only through the character's resolved SR5 settings/source context with SR5 enabled. Settings and authority-state digests accompany it. An explicit unsupported `rccconfigurationpolicy` is unavailable; missing or drifting retained inputs never fall back to ambient settings. Unsupported RCC source/saved effects block this new quote without changing local drone attack rules.

Device Rating and program capacity come from the existing enabled, amended `gear.xml` RCC row, checked against the owned console by `CharacterDroneAutosoftTransaction`. Program slots are a separate source scalar, not a substitute sharing rating. Model and installed-weapon applicability reuse `CharacterRccAutosoftQuery` and the existing typed autosoft resolver. No Android rules interpreter is added.

The operation quotes a complete **proposed** autosoft-only RCC roster, allocation, owned connection roster and selected drone's stopped local roster. All selected programs must fit that selected drone; rosters containing programs intended only for other models are outside this bounded operation. Other RCC programs must be stopped. An empty local roster is an explicit proposal to stop local programs, never evidence that saved `equipped` flags describe running state. Ownership transfer, purchase, authoring and source edits remain separate Windows workflows.

The quote includes the exact saved parent binding, a digest of the full typed owned catalog, source policy, owned console/drone/program/weapon proofs, remaining capacities, conflicts and application requirements. It performs no mutation and grants no shared attack. Before shared use, a separate operation must atomically persist/revalidate the complete connection and running state under the workspace lease and account for play actions. Existing RCC attack inspection stays unavailable and the amended local autonomous attack route remains unchanged.
