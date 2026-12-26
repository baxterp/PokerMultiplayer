(() => {
		const phaseNames = ["Waiting for players", "Pre-flop", "Flop", "Turn", "River", "Hand complete", "Game over"];
		const formatMoney = amount => new Intl.NumberFormat("en-GB", {
				style: "currency",
				currency: "GBP",
				maximumFractionDigits: 0
		}).format(amount);
		const byId = id => document.getElementById(id);

		let connection;
		let playerId;
		let currentState;
		let lastNotifiedEvent;
		let shownResultKey;
		let renderedHandNumber;
		let previousPot = 0;
		let stateSyncTimer;
		let lastAnimatedActionKey;
		let lastAnimatedOutcomeHand;
		let lastPrefilledTurn;
		const previousContributions = new Map();
		const previousStacks = new Map();
		const handStartingStacks = new Map();
		const knownHoleCards = new Map();

		function cleanMessage(error, fallback) {
				const text = (error && error.message) || "";
				const match = text.match(/HubException:\s*(.+)$/s);
				if (match) {
						return match[1].trim();
				}
				return /unexpected error occurred invoking/i.test(text) || !text ? fallback : text;
		}

		function showError(message) {
				const error = byId("errorMessage");
				error.textContent = message;
				error.hidden = !message;
				if (message) {
						showToast(message, true);
				}
		}

		function showToast(message, isError = false) {
				const stack = byId("notifications");
				if (!stack || !message) {
						return;
				}

				const toast = document.createElement("div");
				toast.className = isError ? "event-toast is-error" : "event-toast";
				toast.textContent = message;
				stack.append(toast);
				window.setTimeout(() => {
						toast.classList.add("is-leaving");
						window.setTimeout(() => toast.remove(), 300);
				}, 4500);
		}

		function updateBetActionAvailability() {
				const input = byId("betAmount");
				const self = currentState?.players.find(player => player.id.toLowerCase() === playerId);
				const isMyTurn = currentState?.currentPlayerId?.toLowerCase() === playerId;
				const amount = input.valueAsNumber;
				const maximumTarget = self ? self.streetContribution + self.chips : 0;
				const amountExceedsChips = !Number.isFinite(amount) || amount > maximumTarget;
				const callAmount = self && currentState ? currentState.currentBet - self.streetContribution : 0;
				byId("betAction").disabled = !isMyTurn || amountExceedsChips;
				byId("callAction").disabled = !isMyTurn || callAmount <= 0 || amountExceedsChips;
		}

		async function ensureConnection() {
				if (!connection) {
						connection = new signalR.HubConnectionBuilder()
								.withUrl("/pokerHub")
								.build();
						connection.on("StateChanged", async state => {
								if (state) {
									currentState = state;
									render(currentState);
									return;
								}

								try {
									currentState = await connection.invoke("GetState");
									render(currentState);
								} catch (error) {
									showError(error.message);
								}
						});
						connection.onclose(() => showError("Connection lost. You have left the game."));
						connection.onreconnected(async () => {
								try {
									currentState = await connection.invoke("GetState");
									render(currentState);
								} catch (error) {
									showError(error.message);
								}
						});
				}

				if (connection.state === signalR.HubConnectionState.Disconnected) {
						await connection.start();
				}
		}

		async function joinRoom(create, singlePlayer = false) {
				showError("");
				const name = byId("playerName").value.trim();
				if (!name || name.length > 24) {
						showError("Enter a name between 1 and 24 characters.");
						return;
				}

				try {
						await ensureConnection();
						const joined = singlePlayer
								? await connection.invoke("CreateSinglePlayerGame", name)
								: create
										? await connection.invoke("CreateRoom", name)
										: await connection.invoke("JoinRoom", byId("joinCode").value.trim(), name);
						playerId = joined.playerId.toLowerCase();
						currentState = joined.view;
						byId("lobby").hidden = true;
						byId("game").hidden = false;
						render(currentState);
						startStateSync();
						if (singlePlayer) {
								showToast("Solo table ready. You are playing against two bots.");
						} else if (create) {
								showToast(`Room ${joined.code} created. Share the code to invite players.`);
						}
				} catch (error) {
						showError(cleanMessage(error, "Unable to join the game."));
				}
		}

		function startStateSync() {
				if (stateSyncTimer) {
						return;
				}

				stateSyncTimer = window.setInterval(async () => {
						if (!connection || connection.state !== signalR.HubConnectionState.Connected || !playerId) {
								return;
						}

						try {
								const state = await connection.invoke("GetState");
								if (state.isGameOver || state.phase === 6 || state.phase !== currentState?.phase ||
										state.handNumber !== currentState?.handNumber || state.pot !== currentState?.pot ||
										state.message !== currentState?.message) {
									render(state);
								}
						} catch (error) {
								showError(error.message);
						}
				}, 1500);
		}

		function cardKey(card) {
				return `${card.rank}:${card.suit}`;
		}

		function addCard(container, card, animate = false) {
				const element = document.createElement("span");
				const isRed = card.suit === 1 || card.suit === 2;
				const suitSymbol = card.label.slice(-1);
				const rankLabel = card.label.slice(0, -1);
				element.className = `playing-card${animate ? " card-deal" : ""}${isRed ? " red-card" : " black-card"}`;
				element.dataset.card = cardKey(card);
				const corner = document.createElement("span");
				corner.className = "card-corner card-corner-top";
				const rank = document.createElement("span");
				rank.className = "card-rank";
				rank.textContent = rankLabel;
				const suit = document.createElement("span");
				suit.className = "card-suit";
				suit.textContent = suitSymbol;
				corner.append(rank, suit);
				const emblem = document.createElement("span");
				emblem.className = "card-emblem";
				emblem.setAttribute("aria-hidden", "true");
				emblem.textContent = suitSymbol;
				const opposite = document.createElement("span");
				opposite.className = "card-corner card-corner-bottom";
				opposite.setAttribute("aria-hidden", "true");
				opposite.append(rank.cloneNode(true), suit.cloneNode(true));
				element.append(corner, emblem, opposite);
				element.setAttribute("aria-label", card.label);
				container.append(element);
		}

		function updateCards(container, cards, animateNewCards) {
				const existing = new Map(Array.from(container.children, card => [card.dataset.card, card]));
				const expected = new Set(cards.map(cardKey));
				for (const [key, element] of existing) {
						if (!expected.has(key)) {
								element.remove();
						}
				}
				for (const card of cards) {
						if (!existing.has(cardKey(card))) {
								addCard(container, card, animateNewCards);
						}
				}
		}

		function animateChip(sourcePlayer, target, label, styleClass) {
				const effects = byId("chipEffects");
				const table = byId("tableSurface");
				if (!effects || !table) {
						return;
				}

				const chip = document.createElement("span");
				chip.className = `flying-chip ${styleClass}`;
				chip.textContent = label;
				const seat = sourcePlayer && Array.from(byId("players").children).find(element =>
						element.dataset.playerId === sourcePlayer.id.toLowerCase());
				const from = (seat || byId("potLabel")).getBoundingClientRect();
				const to = target.getBoundingClientRect();
				const tableBounds = table.getBoundingClientRect();
				const startX = from.left + from.width / 2;
				const startY = from.top + from.height / 2;
				chip.style.left = `${startX - tableBounds.left}px`;
				chip.style.top = `${startY - tableBounds.top}px`;
				chip.style.setProperty("--chip-x", `${to.left + to.width / 2 - startX}px`);
				chip.style.setProperty("--chip-y", `${to.top + to.height / 2 - startY}px`);
				effects.append(chip);
				chip.addEventListener("animationend", () => chip.remove(), { once: true });
				window.setTimeout(() => chip.remove(), 1500);
		}

		function animateBetChips(state, handChanged) {
				const source = state.players.find(player => player.id.toLowerCase() === state.lastActionPlayerId?.toLowerCase());
				const actionKey = `${state.handNumber}:${state.lastActionNumber}`;
				if (!handChanged && state.lastActionAmount > 0 && source && actionKey !== lastAnimatedActionKey) {
						lastAnimatedActionKey = actionKey;
						animateChip(source, byId("potLabel"), `£${formatCompactMoney(state.lastActionAmount)}`, "chip-to-pot");
				}
				previousPot = state.pot;
		}

		function animateHandOutcome(state, handChanged) {
				if (handChanged || state.phase !== 5 && state.phase !== 6 || lastAnimatedOutcomeHand === state.handNumber) {
						return;
				}

				lastAnimatedOutcomeHand = state.handNumber;
				for (const player of state.players) {
						const previous = handStartingStacks.get(player.id.toLowerCase());
						if (previous === undefined || player.chips === previous) {
								continue;
						}

						const seat = Array.from(byId("players").children).find(element =>
								element.dataset.playerId === player.id.toLowerCase());
						const isWinner = player.chips > previous;
						const target = isWinner ? seat : byId("potLabel");
						if (!target) {
								continue;
						}
						animateChip(isWinner ? null : player, target,
								`${isWinner ? "+" : "−"}£${formatCompactMoney(Math.abs(player.chips - previous))}`,
								isWinner ? "chip-win" : "chip-loss");
				}
		}

		function formatCompactMoney(amount) {
				return new Intl.NumberFormat("en-GB", { notation: "compact", maximumFractionDigits: 1 }).format(amount);
		}

		function renderEquity(state) {
				const meter = byId("equityMeter");
				const equity = state.playerEquity;
				if (typeof equity !== "number" || !Number.isFinite(equity)) {
						meter.hidden = true;
						return;
				}

				const percentage = Math.round(Math.max(0, Math.min(1, equity)) * 100);
				meter.hidden = false;
				byId("equityValue").textContent = `${percentage}%`;
				const progress = byId("equityProgress");
				progress.value = percentage;
				progress.setAttribute("aria-valuetext", `${percentage}% estimated equity`);
		}

		function showGameResult(state) {
				const handWinners = state.handWinnerNames || [];
				const isGameOver = state.isGameOver === true || Boolean(state.winnerPlayerId) || state.phase === 6;
				const playerLost = playerId && !state.players.some(player => player.id.toLowerCase() === playerId);
				const resultKey = isGameOver
						? `game:${state.winnerPlayerId || state.winnerName || handWinners.join("|") || state.handNumber}`
						: state.phase === 5 && handWinners.length ? `hand:${state.handNumber}` : null;
				if (!resultKey) {
						return;
				}

				const winner = state.players.find(player =>
						player.id.toLowerCase() === state.winnerPlayerId?.toLowerCase() && player.chips > 0)
						|| state.players.find(player => player.chips > 0);
				const winnerName = state.winnerName || winner?.name || handWinners[0] || "A player";
				byId("winnerTitle").textContent = isGameOver ? "Game over" : "Hand complete";
				byId("winnerMessage").textContent = isGameOver
						? playerLost
							? state.winnerPlayerId ? `You lost the game. ${winnerName} wins.` : "You have been eliminated. You lost the game."
							: `${winnerName} wins the game!`
						: `${handWinners.join(" and ")} ${handWinners.length === 1 ? "wins" : "win"} the hand!`;
				if (shownResultKey !== resultKey) {
						shownResultKey = resultKey;
						const modal = byId("winnerModal");
						if (!modal.open) {
								modal.showModal();
						}
				}
		}

		function render(state) {
				const previousChips = previousStacks.get(playerId);
				const handChanged = renderedHandNumber !== state.handNumber;
				if (handChanged) {
						previousPot = 0;
						previousContributions.clear();
						lastAnimatedActionKey = null;
						previousStacks.clear();
						handStartingStacks.clear();
						lastAnimatedOutcomeHand = null;
						knownHoleCards.clear();
						renderedHandNumber = state.handNumber;
				}
				currentState = state;
				showGameResult(state);
				animateHandOutcome(state, handChanged);
				try {
						animateBetChips(state, handChanged);
				} catch (error) {
						console.warn("Unable to animate bet chips.", error);
				}
				const eventKey = `${state.handNumber}:${state.lastActionNumber}:${state.message || ""}`;
				if (state.message && eventKey !== lastNotifiedEvent) {
						showToast(state.message);
				}
				lastNotifiedEvent = state.message ? eventKey : null;
				const isSoloGame = state.players.some(player => player.isBot);
				byId("roomCodeLabel").textContent = isSoloGame ? "SOLO TABLE" : "ROOM CODE";
				byId("roomCode").textContent = isSoloGame ? "You vs. two bots" : state.code;
				byId("copyCode").hidden = isSoloGame;
				byId("phaseLabel").textContent = phaseNames[state.phase] || "Game";
				byId("handNumber").textContent = state.handNumber ? `Hand ${state.handNumber}` : "No hand started";
				byId("potLabel").textContent = `Pot ${formatMoney(state.pot)}`;
				byId("gameMessage").textContent = state.message || "";
				const players = byId("players");
				players.replaceChildren();
				const biggestCash = state.players.reduce((biggest, player) => Math.max(biggest, player.chips), 0);
				for (const player of state.players) {
						const seat = document.createElement("article");
						const seatClasses = ["player-seat"];
						if (player.id.toLowerCase() === state.currentPlayerId?.toLowerCase()) {
								seatClasses.push("current-turn");
						}
						if (player.chips === biggestCash) {
								seatClasses.push("cash-leader");
						}
						seat.className = seatClasses.join(" ");
						seat.dataset.playerId = player.id.toLowerCase();
						const name = document.createElement("strong");
						name.textContent = player.name + (player.id.toLowerCase() === playerId ? " (you)" : "");
						const balance = document.createElement("span");
						balance.className = "player-balance";
						balance.textContent = formatMoney(player.chips);
						const status = document.createElement("span");
						status.className = "player-status";
						const playerStatus = player.folded ? "Folded" : player.allIn ? "All in" : !player.isConnected && !player.isBot ? "Disconnected" : player.id.toLowerCase() === state.hostPlayerId.toLowerCase() ? "Host" : "In game";
						status.textContent = player.isBot ? `${playerStatus} · Bot` : playerStatus;
						seat.append(name, balance, status);
						if (player.holeCards) {
										const cards = document.createElement("div");
								cards.className = "cards-row small-cards";
										const playerKey = player.id.toLowerCase();
										const knownCards = knownHoleCards.get(playerKey) || new Set();
										const shouldAnimate = player.holeCards.some(card => !knownCards.has(cardKey(card)));
										updateCards(cards, player.holeCards, shouldAnimate);
										knownHoleCards.set(playerKey, new Set(player.holeCards.map(cardKey)));
								seat.append(cards);
						}
						if (player.bestHandName) {
								const bestHand = document.createElement("span");
								bestHand.className = "best-hand-label";
								bestHand.textContent = `Best hand: ${player.bestHandName}`;
								seat.append(bestHand);
						}
						players.append(seat);
						previousStacks.set(player.id.toLowerCase(), player.chips);
						if (handChanged) {
								handStartingStacks.set(player.id.toLowerCase(), player.chips);
						}
				}
				previousContributions.clear();
				for (const player of state.players) {
						previousContributions.set(player.id.toLowerCase(), player.streetContribution);
				}

				const board = byId("communityCards");
				updateCards(board, state.communityCards, true);
				const privateCards = byId("privateCards");
				const self = state.players.find(player => player.id.toLowerCase() === playerId);
				updateCards(privateCards, self?.holeCards || [], handChanged);
				const privateBestHand = byId("privateBestHand");
				privateBestHand.hidden = !self?.bestHandName;
				privateBestHand.textContent = self?.bestHandName ? `Current best hand: ${self.bestHandName}` : "";
				renderEquity(state);

				const phaseWaiting = state.phase === 0;
				const phaseComplete = state.phase === 5;
				const betAmount = byId("betAmount");
				const myTurnNow = state.currentPlayerId?.toLowerCase() === playerId;
				const turnKey = myTurnNow ? `${state.handNumber}:${state.phase}:${state.lastActionNumber}` : null;
				if (self && myTurnNow) {
						// Once per turn: suggest the lowest legal raise (or the opening bet).
						if (turnKey !== lastPrefilledTurn) {
								lastPrefilledTurn = turnKey;
								const suggestion = state.currentBet > 0 ? state.currentBet + state.minimumRaise : state.minimumBet;
								betAmount.value = Math.min(suggestion, self.streetContribution + self.chips);
						}
				} else if (self && (handChanged || phaseComplete || state.phase === 6 || self.chips < previousChips || lastPrefilledTurn)) {
						lastPrefilledTurn = null;
						betAmount.value = Math.min(state.minimumBet, self.chips);
				}
				const isHost = state.hostPlayerId.toLowerCase() === playerId;
				byId("waitingMessage").hidden = !phaseWaiting || isSoloGame;
				byId("startHand").hidden = !(isHost && (phaseWaiting || phaseComplete));
				byId("startHand").disabled = state.players.length < 2;
				byId("startHand").textContent = phaseComplete ? "Deal next hand" : "Start hand";

				const myTurn = state.currentPlayerId?.toLowerCase() === playerId;
				byId("actionControls").hidden = !myTurn;
				if (myTurn) {
						const ownContribution = self.streetContribution;
						const callAmount = Math.max(0, state.currentBet - ownContribution);
						byId("checkAction").disabled = callAmount > 0;
						byId("callAction").disabled = callAmount === 0;
						byId("callAction").textContent = callAmount > 0 ? `Call ${formatMoney(callAmount)}` : "Call";
						byId("betAction").textContent = state.currentBet > 0 ? "Raise" : "Bet";
						betAmount.min = state.currentBet > 0 ? state.currentBet + state.minimumRaise : state.minimumBet;
						betAmount.max = ownContribution + self.chips;
				}
				updateBetActionAvailability();
		}

		async function act(action, amount = 0) {
				showError("");
				try {
						const state = await connection.invoke("Act", action, amount);
						render(state);
				} catch (error) {
						showError(cleanMessage(error, "That action could not be completed."));
				}
		}

		byId("createRoom").addEventListener("click", () => joinRoom(true));
		byId("createSoloGame").addEventListener("click", () => joinRoom(false, true));
		byId("joinRoom").addEventListener("click", () => joinRoom(false));
		byId("closeWinnerModal").addEventListener("click", () => byId("winnerModal").close());
		byId("copyCode").addEventListener("click", async () => {
				try {
						await navigator.clipboard.writeText(byId("roomCode").textContent);
						byId("copyCode").textContent = "Copied";
						showToast("Room code copied to clipboard.");
				} catch {
						showError("Unable to copy the code. Select and copy it instead.");
				}
		});
		byId("startHand").addEventListener("click", async () => {
				try {
						render(await connection.invoke("StartHand"));
				} catch (error) {
						showError(cleanMessage(error, "Unable to start the hand."));
				}
		});
		byId("checkAction").addEventListener("click", () => act("Check"));
		byId("callAction").addEventListener("click", () => act("Call"));
		byId("foldAction").addEventListener("click", () => act("Fold"));
		byId("betAmount").addEventListener("input", updateBetActionAvailability);
		byId("betAction").addEventListener("click", () => {
				const action = currentState.currentBet > 0 ? "Raise" : "Bet";
				const amount = Number(byId("betAmount").value);
				const self = currentState.players.find(player => player.id.toLowerCase() === playerId);
				const allIn = self && amount === self.streetContribution + self.chips;
				const minimum = currentState.currentBet > 0
						? currentState.currentBet + currentState.minimumRaise
						: currentState.minimumBet;
				if (amount < minimum && !allIn) {
						showError(currentState.currentBet > 0
								? `The minimum raise is to ${formatMoney(minimum)}.`
								: `The opening bet must be at least ${formatMoney(minimum)}.`);
						return;
				}
				act(action, amount);
		});
})();
