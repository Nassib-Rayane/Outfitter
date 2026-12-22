// OutfitterProbe: writes down what NPCs really wear, for Outfitter to compare with its prediction.
//
// Read only: it changes no record, no actor and nothing in the save. One JSON Lines file per game
// session goes to <SKSE log folder>\OutfitterProbe\<date>.jsonl:
//   {"ev":"session",...}    versions
//   {"ev":"npc",...}        default and sleep outfit of an NPC record   (stage: see below)
//   {"ev":"outfit",...}     items of an outfit record
//   {"ev":"list",...}       entries of a leveled list an outfit holds
//   {"ev":"met",...}        an actor that just appeared: which NPC it was made from
//   {"ev":"actor",...}      an actor seen in game: who it is and what it wears
// Records are written at three stages. "listener" is this plugin's own turn at kDataLoaded,
// "ready" is the first task after every plugin had its turn, "game" is after a game started or
// loaded. Later stages only hold what changed since the one before, so the order in which other
// plugins patch records can be read from the file.
//
// Forms are written as Mutagen does, "0123AB:Plugin.esp"; forms made at runtime as "FF00089C".

namespace
{
	using Clock = std::chrono::steady_clock;

	constexpr auto FirstLook = 2s;   // after an actor loads: SPID dresses it before its 3D does
	constexpr auto LookAgain = 30s;  // then regularly, to catch what scripts change
	constexpr std::size_t KeptSessions = 20;

	std::ofstream g_out;

	// ---- JSON ----------------------------------------------------------------------------------

	bool IsUtf8(std::string_view a_text)
	{
		for (std::size_t i = 0; i < a_text.size();) {
			const auto c = static_cast<unsigned char>(a_text[i]);
			const int  more = c < 0x80 ? 0 : (c >> 5) == 6 ? 1 : (c >> 4) == 14 ? 2 : (c >> 3) == 30 ? 3 : -1;
			if (more < 0 || i + more >= a_text.size()) return false;
			for (int k = 1; k <= more; ++k) {
				if ((static_cast<unsigned char>(a_text[i + k]) >> 6) != 2) return false;
			}
			i += more + 1;
		}
		return true;
	}

	std::string Quote(std::string_view a_text)
	{
		const bool  utf8 = IsUtf8(a_text);
		std::string out = "\"";
		for (const char ch : a_text) {
			const auto c = static_cast<unsigned char>(ch);
			if (ch == '"' || ch == '\\') {
				out += '\\';
				out += ch;
			} else if (c < 0x20 || (c >= 0x80 && !utf8)) {
				out += std::format("\\u{:04x}", c);
			} else {
				out += ch;
			}
		}
		return out + '"';
	}

	std::string Ref(const RE::TESForm* a_form)
	{
		if (!a_form) return "";
		// By load order slot, not by the file the form is read from: a plugin can add records to
		// the ID space of its master.
		const auto id = a_form->GetFormID();
		auto       data = RE::TESDataHandler::GetSingleton();
		const auto file = id >= 0xFF000000 || !data ? nullptr :
			(id >> 24) == 0xFE ? data->LookupLoadedLightModByIndex(static_cast<std::uint16_t>((id >> 12) & 0xFFF)) :
								 data->LookupLoadedModByIndex(static_cast<std::uint8_t>(id >> 24));
		if (!file) return std::format("{:08X}", id);
		return std::format("{:06X}:{}", file->IsLight() ? id & 0xFFF : id & 0xFFFFFF, file->GetFilename());
	}

	std::string QRef(const RE::TESForm* a_form) { return a_form ? Quote(Ref(a_form)) : "null"; }

	template <class Range, class Fn>
	std::string Array(const Range& a_range, Fn a_write)
	{
		std::string out = "[";
		for (const auto& item : a_range) {
			const std::string text = a_write(item);
			if (text.empty()) continue;
			if (out.size() > 1) out += ',';
			out += text;
		}
		return out + ']';
	}

	// ---- Records -------------------------------------------------------------------------------

	std::unordered_map<RE::FormID, std::string> g_written;  // last line written per record

	void WriteRecord(RE::FormID a_id, std::string_view a_kind, std::string_view a_stage, const std::string& a_body)
	{
		auto& last = g_written[a_id];
		if (last == a_body) return;
		last = a_body;
		g_out << "{\"ev\":\"" << a_kind << "\",\"stage\":\"" << a_stage << "\"," << a_body << "}\n";
	}

	void WriteList(RE::TESLeveledList* a_list, RE::TESForm* a_form, std::string_view a_stage, std::unordered_set<RE::FormID>& a_seen)
	{
		if (!a_seen.insert(a_form->GetFormID()).second) return;
		std::string entries = "[";
		for (const auto& entry : a_list->entries) {
			if (!entry.form) continue;
			if (entries.size() > 1) entries += ',';
			entries += std::format("[{},{},{}]", QRef(entry.form), entry.level, entry.count);
			if (auto inner = entry.form->As<RE::TESLevItem>()) WriteList(inner, inner, a_stage, a_seen);
		}
		WriteRecord(a_form->GetFormID(), "list", a_stage,
			std::format("\"form\":{},\"chanceNone\":{},\"flags\":{},\"entries\":{}]", QRef(a_form),
				static_cast<int>(a_list->chanceNone), static_cast<int>(a_list->llFlags), entries));
	}

	void WriteRecords(std::string_view a_stage)
	{
		auto data = RE::TESDataHandler::GetSingleton();
		if (!data || !g_out) return;
		const auto                     start = Clock::now();
		std::unordered_set<RE::FormID> lists;
		for (auto npc : data->GetFormArray<RE::TESNPC>()) {
			if (!npc || npc->GetFormID() >= 0xFF000000) continue;
			WriteRecord(npc->GetFormID(), "npc", a_stage,
				std::format("\"form\":{},\"outfit\":{},\"sleep\":{}", QRef(npc), QRef(npc->defaultOutfit), QRef(npc->sleepOutfit)));
		}
		for (auto outfit : data->GetFormArray<RE::BGSOutfit>()) {
			if (!outfit) continue;
			WriteRecord(outfit->GetFormID(), "outfit", a_stage,
				std::format("\"form\":{},\"items\":{}", QRef(outfit),
					Array(outfit->outfitItems, [](RE::TESForm* a_item) { return a_item ? QRef(a_item) : std::string{}; })));
			for (auto item : outfit->outfitItems) {
				if (auto list = item ? item->As<RE::TESLevItem>() : nullptr) WriteList(list, list, a_stage, lists);
			}
		}
		g_out.flush();
		g_out.flush();
		logger::info("{}: records written in {} ms", a_stage,
			std::chrono::duration_cast<std::chrono::milliseconds>(Clock::now() - start).count());
	}

	// ---- Actors --------------------------------------------------------------------------------

	struct Watched
	{
		Clock::time_point due;
		int               looks = 0;
		std::string       last;  // what it wore
	};

	// Main thread only.
	std::unordered_map<RE::FormID, Watched> g_watched;

	std::string Outfit(RE::Actor* a_actor, RE::TESNPC* a_npc)
	{
		std::string worn, carried;
		auto        inventory = a_actor->GetInventory([](RE::TESBoundObject& a_object) { return a_object.IsArmor(); });
		// Sorted, so an unchanged outfit gives the same text each time.
		std::map<RE::FormID, std::pair<RE::TESBoundObject*, RE::InventoryEntryData*>> sorted;
		for (auto& [object, held] : inventory) {
			if (held.first > 0 && held.second) sorted[object->GetFormID()] = { object, held.second.get() };
		}
		for (auto& [id, held] : sorted) {
			bool       isWorn = false;
			RE::FormID outfit = 0;
			if (held.second->extraLists) {
				for (auto extra : *held.second->extraLists) {
					if (!extra) continue;
					const bool here = extra->HasType(RE::ExtraDataType::kWorn) || extra->HasType(RE::ExtraDataType::kWornLeft);
					auto       from = extra->GetByType<RE::ExtraOutfitItem>();
					if (from && (here || !isWorn)) outfit = from->id;
					isWorn = isWorn || here;
				}
			}
			auto& list = isWorn ? worn : carried;
			if (!list.empty()) list += ',';
			auto outfitForm = outfit ? RE::TESForm::LookupByID(outfit) : nullptr;
			list += std::format("[{},{}]", QRef(held.first), outfit ? (outfitForm ? QRef(outfitForm) : Quote(std::format("{:08X}", outfit))) : "null"s);
		}
		return std::format("\"outfit\":{},\"worn\":[{}],\"carried\":[{}]", QRef(a_npc->defaultOutfit), worn, carried);
	}

	void Look(RE::Actor* a_actor, Watched& a_watched)
	{
		auto npc = a_actor->GetActorBase();
		if (!npc) return;
		const auto outfit = Outfit(a_actor, npc);
		const int  look = a_watched.looks++;
		if (look > 0 && outfit == a_watched.last) return;
		a_watched.last = outfit;

		std::string line = std::format("{{\"ev\":\"actor\",\"look\":{},\"ref\":{},\"base\":{}", look, QRef(a_actor), QRef(npc));
		if (look == 0) {
			auto leveled = a_actor->extraList.GetByType<RE::ExtraLeveledCreature>();
			auto cell = a_actor->GetParentCell();
			auto name = a_actor->GetDisplayFullName();
			const auto skills = Array(npc->playerSkills.values, [](std::uint8_t a_value) { return std::to_string(a_value); });
			line += std::format(",\"original\":{},\"template\":{},\"baseTemplate\":{},\"editorLocation\":{},\"skills\":{},\"name\":{},\"race\":{},\"class\":{},\"female\":{},\"level\":{},\"unique\":{},\"summonable\":{},\"teammate\":{},\"cell\":{},\"location\":{}",
				QRef(leveled ? leveled->originalBase : nullptr), QRef(leveled ? leveled->templateBase : nullptr), QRef(npc->baseTemplateForm), QRef(a_actor->GetEditorLocation()), skills, Quote(name ? name : ""),
				QRef(a_actor->GetRace()), QRef(npc->npcClass), npc->IsFemale(), a_actor->GetLevel(), npc->IsUnique(), npc->IsSummonable(),
				a_actor->IsPlayerTeammate(), QRef(cell), QRef(a_actor->GetCurrentLocation()));
			line += ",\"factions\":" + Array(npc->factions, [](const RE::FACTION_RANK& a_rank) { return a_rank.faction ? QRef(a_rank.faction) : std::string{}; });
			std::vector<RE::BGSKeyword*> keywords;
			npc->ForEachKeyword([&](RE::BGSKeyword* a_keyword) {
				if (a_keyword) keywords.push_back(a_keyword);
				return RE::BSContainer::ForEachResult::kContinue;
			});
			line += ",\"keywords\":" + Array(keywords, [](RE::BGSKeyword* a_keyword) { return Quote(a_keyword->GetFormEditorID()); });
		}
		line += std::format(",\"dead\":{},{}}}\n", a_actor->IsDead(), outfit);
		g_out << line;
	}

	/// Who an actor is, written as it appears: SPID's log tells what it was given, not what NPC it was made from.
	void Meet(RE::Actor* a_actor)
	{
		auto npc = a_actor->GetActorBase();
		if (!npc || !g_out) return;
		auto leveled = a_actor->extraList.GetByType<RE::ExtraLeveledCreature>();
		auto name = a_actor->GetDisplayFullName();
		auto player = RE::PlayerCharacter::GetSingleton();
		g_out << std::format("{{\"ev\":\"met\",\"ref\":{},\"base\":{},\"original\":{},\"template\":{},\"name\":{},\"player\":{}}}\n", QRef(a_actor), QRef(npc),
			QRef(leveled ? leveled->originalBase : nullptr), QRef(leveled ? leveled->templateBase : nullptr), Quote(name ? name : ""), player ? player->GetLevel() : 0);
	}

	/// Finds the NPCs that appeared. The game's "object loaded" event is not sent for those drawn from
	/// leveled lists, bandits first of all, so its own lists of active actors are read instead.
	bool FindNew(Clock::time_point a_now)
	{
		auto lists = RE::ProcessLists::GetSingleton();
		if (!lists) return false;
		bool found = false;
		for (auto handles : { &lists->highActorHandles, &lists->middleHighActorHandles, &lists->middleLowActorHandles, &lists->lowActorHandles }) {
			for (const auto& handle : *handles) {
				const auto actor = handle.get();
				if (!actor || actor->IsPlayerRef() || actor->IsDeleted() || !actor->Is3DLoaded()) continue;
				if (!g_watched.try_emplace(actor->GetFormID(), Watched{ a_now + FirstLook }).second) continue;
				Meet(actor.get());
				found = true;
			}
		}
		return found;
	}

	void Tick()
	{
		if (!g_out) return;
		const auto now = Clock::now();
		bool       wrote = FindNew(now);
		for (auto it = g_watched.begin(); it != g_watched.end();) {
			if (it->second.due > now) {
				++it;
				continue;
			}
			auto actor = RE::TESForm::LookupByID<RE::Actor>(it->first);
			if (!actor || actor->IsDeleted() || !actor->Is3DLoaded()) {
				it = g_watched.erase(it);  // seen again as a first look when it loads again
				continue;
			}
			Look(actor, it->second);
			it->second.due = now + LookAgain;
			wrote = true;
			++it;
		}
		if (wrote) g_out.flush();
	}

	// ---- Session -------------------------------------------------------------------------------

	void Open()
	{
		auto dir = logger::log_directory();
		if (!dir) return;
		const auto      folder = *dir / "OutfitterProbe";
		std::error_code error;
		std::filesystem::create_directories(folder, error);
		std::vector<std::filesystem::path> old;
		for (const auto& entry : std::filesystem::directory_iterator(folder, error)) {
			if (entry.path().extension() == ".jsonl") old.push_back(entry.path());
		}
		std::sort(old.begin(), old.end());
		for (std::size_t i = 0; i + KeptSessions <= old.size(); ++i) std::filesystem::remove(old[i], error);

		const auto now = std::chrono::zoned_time{ std::chrono::current_zone(), std::chrono::floor<std::chrono::seconds>(std::chrono::system_clock::now()) };
		const auto path = folder / std::format("{:%Y%m%d-%H%M%S}.jsonl", now);
		g_out.open(path, std::ios::binary | std::ios::trunc);
		g_out << std::format("{{\"ev\":\"session\",\"version\":1,\"started\":\"{:%Y-%m-%dT%H:%M:%S}\",\"runtime\":\"{}\"}}\n", now, REL::Module::get().version().string());
		g_out.flush();
		logger::info("writing {}", path.string());
	}

	void StartTicking()
	{
		static std::atomic_bool started = false;
		if (started.exchange(true)) return;
		std::thread([] {
			while (true) {
				std::this_thread::sleep_for(1s);
				SKSE::GetTaskInterface()->AddTask(Tick);
			}
		}).detach();
	}

	void OnMessage(SKSE::MessagingInterface::Message* a_message)
	{
		switch (a_message->type) {
		case SKSE::MessagingInterface::kDataLoaded:
			Open();
			WriteRecords("listener");
			SKSE::GetTaskInterface()->AddTask([] { WriteRecords("ready"); });
			StartTicking();  // not at the start of a game: "coc" from the main menu sends no message for it
			break;
		case SKSE::MessagingInterface::kPreLoadGame:
			g_watched.clear();
			break;
		case SKSE::MessagingInterface::kNewGame:
		case SKSE::MessagingInterface::kPostLoadGame:
			if (g_out) {
				g_out << std::format("{{\"ev\":\"game\",\"new\":{}}}\n", a_message->type == SKSE::MessagingInterface::kNewGame);
				WriteRecords("game");
			}
			break;
		default:
			break;
		}
	}

	void SetUpLog()
	{
		auto dir = logger::log_directory();
		if (!dir) return;
		auto log = std::make_shared<spdlog::logger>("global", std::make_shared<spdlog::sinks::basic_file_sink_mt>((*dir / "OutfitterProbe.log").string(), true));
		log->set_level(spdlog::level::info);
		log->flush_on(spdlog::level::info);
		log->set_pattern("[%Y-%m-%d %H:%M:%S.%e] [%l] %v");
		spdlog::set_default_logger(std::move(log));
	}
}

SKSEPluginLoad(const SKSE::LoadInterface* a_skse)
{
	SKSE::Init(a_skse, { .log = false });
	SetUpLog();
	logger::info("OutfitterProbe loaded");
	SKSE::GetMessagingInterface()->RegisterListener(OnMessage);
	return true;
}
