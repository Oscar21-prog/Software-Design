import i18n from '../../i18n';

const cardsEn = {
  cardsUi: {
    intro: 'Manage your cards, limits and credit repayments in one place.',
    yourCards: 'Your cards',
    noCards: 'You do not have any cards yet.',
    activeCards: 'Active cards',
    totalCards: 'Total cards',
    availableCredit: 'Available credit',
    selectCard: 'View card details',
    account: 'Account',
    chooseAccount: 'Choose an open EUR account',
    noAccounts: 'No open EUR accounts are available.',
    replacePrompt: 'Replacement selected. Submit the matching card form to continue.',
    cancelReplacement: 'Cancel replacement',
    orderSection: 'Get a card',
    cardActions: 'Card actions',
    activationHelp: 'Confirm activation with the six-digit code sent for this card.',
    repaymentHelp: 'Choose an open EUR account to repay the outstanding balance.',
    repaymentPending: 'Repayment created. Complete SCA to confirm it.',
    activationDone: 'Card activated.',
    repaymentDone: 'Credit repayment completed.',
    orderDone: 'Card request submitted.',
    orderRejected: 'The credit card request was not approved.',
    limitsSaved: 'Card limits updated.',
    replaceDebit: 'Order replacement debit card',
    replaceCredit: 'Request replacement credit card',
    loadFailed: 'Could not load card information.',
    accountLoadFailed: 'Could not load your accounts.',
    actionFailed: 'The card action could not be completed.',
    saving: 'Saving...',
  },
};

const cardsLt = {
  cardsUi: {
    intro: 'Tvarkykite debeto ir kredito korteles, limitus bei kredito įmokas vienoje vietoje.',
    yourCards: 'Jūsų kortelės',
    noCards: 'Kortelių dar neturite.',
    activeCards: 'Aktyvios kortelės',
    totalCards: 'Iš viso kortelių',
    availableCredit: 'Laisvas kreditas',
    selectCard: 'Peržiūrėti kortelės informaciją',
    account: 'Sąskaita',
    chooseAccount: 'Pasirinkite atvirą EUR sąskaitą',
    noAccounts: 'Atvirų EUR sąskaitų nėra.',
    replacePrompt: 'Pasirinktas kortelės pakeitimas. Tęskite pateikdami atitinkamą kortelės prašymą.',
    cancelReplacement: 'Atšaukti keitimą',
    orderSection: 'Gauti kortelę',
    cardActions: 'Kortelės veiksmai',
    activationHelp: 'Patvirtinkite aktyvavimą kortelei išsiųstu šešių skaitmenų kodu.',
    repaymentHelp: 'Pasirinkite atvirą EUR sąskaitą kredito įsiskolinimui padengti.',
    repaymentPending: 'Padengimo prašymas sukurtas. Patvirtinkite jį SCA kodu.',
    activationDone: 'Kortelė aktyvuota.',
    repaymentDone: 'Kredito įmoka atlikta.',
    orderDone: 'Kortelės prašymas pateiktas.',
    orderRejected: 'Kreditinės kortelės prašymas nepatvirtintas.',
    limitsSaved: 'Kortelės limitai atnaujinti.',
    replaceDebit: 'Užsakyti debeto kortelės pakaitalą',
    replaceCredit: 'Prašyti kreditinės kortelės pakaitalo',
    loadFailed: 'Nepavyko įkelti kortelės informacijos.',
    accountLoadFailed: 'Nepavyko įkelti sąskaitų.',
    actionFailed: 'Nepavyko atlikti kortelės veiksmo.',
    saving: 'Saugoma...',
  },
};

export function ensureCardsTranslations() {
  if (!i18n.exists('cardsUi.yourCards')) {
    i18n.addResourceBundle('EN', 'translation', cardsEn, true, true);
    i18n.addResourceBundle('LT', 'translation', cardsLt, true, true);
  }
}
