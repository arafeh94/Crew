'use strict';
/* Salaty (prayer times) — athkar from Hisn al-Muslim: Arabic (one line per array item), meaning, how many times, source. */
(function (root, factory) {
  if (typeof module === 'object' && module.exports) module.exports = factory();
  else root.ATHKAR = factory();
})(typeof self !== 'undefined' ? self : this, function () {
  const BASMALA = 'بِسْمِ اللَّهِ الرَّحْمَٰنِ الرَّحِيمِ';
  const KURSI = {
    ar: ['اللَّهُ لَا إِلَٰهَ إِلَّا هُوَ الْحَيُّ الْقَيُّومُ ۚ لَا تَأْخُذُهُ سِنَةٌ وَلَا نَوْمٌ ۚ',
      'لَّهُ مَا فِي السَّمَاوَاتِ وَمَا فِي الْأَرْضِ ۗ مَن ذَا الَّذِي يَشْفَعُ عِندَهُ إِلَّا بِإِذْنِهِ ۚ',
      'يَعْلَمُ مَا بَيْنَ أَيْدِيهِمْ وَمَا خَلْفَهُمْ ۖ وَلَا يُحِيطُونَ بِشَيْءٍ مِّنْ عِلْمِهِ إِلَّا بِمَا شَاءَ ۚ',
      'وَسِعَ كُرْسِيُّهُ السَّمَاوَاتِ وَالْأَرْضَ ۖ وَلَا يَئُودُهُ حِفْظُهُمَا ۚ وَهُوَ الْعَلِيُّ الْعَظِيمُ'],
    en: 'Ayat al-Kursi: Allah, there is no god but He, the Ever-Living, the Sustainer of all. Neither drowsiness nor sleep overtakes Him…',
    src: 'Al-Baqarah 255',
  };
  const IKHLAS = {
    ar: [BASMALA, 'قُلْ هُوَ اللَّهُ أَحَدٌ', 'اللَّهُ الصَّمَدُ', 'لَمْ يَلِدْ وَلَمْ يُولَدْ', 'وَلَمْ يَكُن لَّهُ كُفُوًا أَحَدٌ'],
    en: 'Surat al-Ikhlas: Say, He is Allah, the One; Allah, the Eternal Refuge…',
    src: 'Al-Ikhlas 112',
  };
  const FALAQ = {
    ar: [BASMALA, 'قُلْ أَعُوذُ بِرَبِّ الْفَلَقِ', 'مِن شَرِّ مَا خَلَقَ', 'وَمِن شَرِّ غَاسِقٍ إِذَا وَقَبَ', 'وَمِن شَرِّ النَّفَّاثَاتِ فِي الْعُقَدِ', 'وَمِن شَرِّ حَاسِدٍ إِذَا حَسَدَ'],
    en: 'Surat al-Falaq: Say, I seek refuge in the Lord of daybreak, from the evil of what He created…',
    src: 'Al-Falaq 113',
  };
  const NAS = {
    ar: [BASMALA, 'قُلْ أَعُوذُ بِرَبِّ النَّاسِ', 'مَلِكِ النَّاسِ', 'إِلَٰهِ النَّاسِ', 'مِن شَرِّ الْوَسْوَاسِ الْخَنَّاسِ', 'الَّذِي يُوَسْوِسُ فِي صُدُورِ النَّاسِ', 'مِنَ الْجِنَّةِ وَالنَّاسِ'],
    en: 'Surat an-Nas: Say, I seek refuge in the Lord of mankind, the King of mankind, the God of mankind…',
    src: 'An-Nas 114',
  };
  const quls = (n, src) => [IKHLAS, FALAQ, NAS].map(s => Object.assign({}, s, { n, src: s.src + '  ·  ' + src }));

  const ISTIGHFAR_SAYYID = {
    ar: ['اللَّهُمَّ أَنْتَ رَبِّي لَا إِلَٰهَ إِلَّا أَنْتَ، خَلَقْتَنِي وَأَنَا عَبْدُكَ،',
      'وَأَنَا عَلَى عَهْدِكَ وَوَعْدِكَ مَا اسْتَطَعْتُ، أَعُوذُ بِكَ مِنْ شَرِّ مَا صَنَعْتُ،',
      'أَبُوءُ لَكَ بِنِعْمَتِكَ عَلَيَّ، وَأَبُوءُ بِذَنْبِي، فَاغْفِرْ لِي فَإِنَّهُ لَا يَغْفِرُ الذُّنُوبَ إِلَّا أَنْتَ'],
    en: 'O Allah, You are my Lord; there is no god but You. You created me and I am Your servant, and I keep Your covenant and promise as best I can. I seek refuge in You from the evil of what I have done. I acknowledge Your favour upon me and I acknowledge my sin, so forgive me, for none forgives sins but You.',
    src: 'Bukhari 6306', n: 1,
  };
  const BISMILLAH_LA_YADURR = {
    ar: ['بِسْمِ اللَّهِ الَّذِي لَا يَضُرُّ مَعَ اسْمِهِ شَيْءٌ', 'فِي الْأَرْضِ وَلَا فِي السَّمَاءِ وَهُوَ السَّمِيعُ الْعَلِيمُ'],
    en: 'In the name of Allah, with whose name nothing on earth or in the heavens can cause harm, and He is the All-Hearing, the All-Knowing.',
    src: 'Abu Dawud 5088, Tirmidhi 3388', n: 3,
  };
  const RADITU = {
    ar: ['رَضِيتُ بِاللَّهِ رَبًّا، وَبِالْإِسْلَامِ دِينًا،', 'وَبِمُحَمَّدٍ صَلَّى اللَّهُ عَلَيْهِ وَسَلَّمَ نَبِيًّا'],
    en: 'I am pleased with Allah as my Lord, with Islam as my religion and with Muhammad ﷺ as my Prophet.',
    src: 'Abu Dawud 5072', n: 3,
  };
  const AFINI = {
    ar: ['اللَّهُمَّ عَافِنِي فِي بَدَنِي، اللَّهُمَّ عَافِنِي فِي سَمْعِي،', 'اللَّهُمَّ عَافِنِي فِي بَصَرِي، لَا إِلَٰهَ إِلَّا أَنْتَ'],
    en: 'O Allah, grant me well-being in my body; O Allah, grant me well-being in my hearing; O Allah, grant me well-being in my sight. There is no god but You.',
    src: 'Abu Dawud 5090', n: 3,
  };
  const HASBIYA = {
    ar: ['حَسْبِيَ اللَّهُ لَا إِلَٰهَ إِلَّا هُوَ', 'عَلَيْهِ تَوَكَّلْتُ وَهُوَ رَبُّ الْعَرْشِ الْعَظِيمِ'],
    en: 'Allah is sufficient for me; there is no god but He. In Him I put my trust, and He is the Lord of the Mighty Throne.',
    src: 'At-Tawbah 129, Abu Dawud 5081', n: 7,
  };
  const TAHLIL = {
    ar: ['لَا إِلَٰهَ إِلَّا اللَّهُ وَحْدَهُ لَا شَرِيكَ لَهُ،', 'لَهُ الْمُلْكُ وَلَهُ الْحَمْدُ، وَهُوَ عَلَىٰ كُلِّ شَيْءٍ قَدِيرٌ'],
    en: 'There is no god but Allah alone, with no partner. His is the dominion and His is the praise, and He has power over all things.',
    src: 'Bukhari 3293, Muslim 2691', n: 100,
  };
  const SUBHAN_BIHAMDIH = {
    ar: ['سُبْحَانَ اللَّهِ وَبِحَمْدِهِ'],
    en: 'Glory be to Allah and praise be to Him.',
    src: 'Muslim 2692', n: 100,
  };

  const morning = [
    { ar: ['أَصْبَحْنَا وَأَصْبَحَ الْمُلْكُ لِلَّهِ، وَالْحَمْدُ لِلَّهِ،',
      'لَا إِلَٰهَ إِلَّا اللَّهُ وَحْدَهُ لَا شَرِيكَ لَهُ، لَهُ الْمُلْكُ وَلَهُ الْحَمْدُ وَهُوَ عَلَىٰ كُلِّ شَيْءٍ قَدِيرٌ،',
      'رَبِّ أَسْأَلُكَ خَيْرَ مَا فِي هَٰذَا الْيَوْمِ وَخَيْرَ مَا بَعْدَهُ، وَأَعُوذُ بِكَ مِنْ شَرِّ مَا فِي هَٰذَا الْيَوْمِ وَشَرِّ مَا بَعْدَهُ،',
      'رَبِّ أَعُوذُ بِكَ مِنَ الْكَسَلِ وَسُوءِ الْكِبَرِ، رَبِّ أَعُوذُ بِكَ مِنْ عَذَابٍ فِي النَّارِ وَعَذَابٍ فِي الْقَبْرِ'],
      en: 'We have reached the morning, and the dominion belongs to Allah, and praise is to Allah… My Lord, I ask You for the good of this day and what follows it, and seek refuge in You from the evil of this day and what follows it…',
      src: 'Muslim 2723', n: 1 },
    { ar: ['اللَّهُمَّ بِكَ أَصْبَحْنَا، وَبِكَ أَمْسَيْنَا،', 'وَبِكَ نَحْيَا، وَبِكَ نَمُوتُ، وَإِلَيْكَ النُّشُورُ'],
      en: 'O Allah, by You we reach the morning and by You we reach the evening, by You we live and by You we die, and to You is the resurrection.',
      src: 'Tirmidhi 3391', n: 1 },
    ISTIGHFAR_SAYYID,
    BISMILLAH_LA_YADURR,
    RADITU,
    { ar: ['سُبْحَانَ اللَّهِ وَبِحَمْدِهِ، عَدَدَ خَلْقِهِ، وَرِضَا نَفْسِهِ،', 'وَزِنَةَ عَرْشِهِ، وَمِدَادَ كَلِمَاتِهِ'],
      en: 'Glory be to Allah and praise Him, by the number of His creation, His pleasure, the weight of His Throne and the ink of His words.',
      src: 'Muslim 2726', n: 3 },
    AFINI,
    HASBIYA,
    Object.assign({}, KURSI, { n: 1 }),
    ...quls(3, 'Abu Dawud 5082'),
    TAHLIL,
    SUBHAN_BIHAMDIH,
  ];

  const evening = [
    { ar: ['أَمْسَيْنَا وَأَمْسَى الْمُلْكُ لِلَّهِ، وَالْحَمْدُ لِلَّهِ،',
      'لَا إِلَٰهَ إِلَّا اللَّهُ وَحْدَهُ لَا شَرِيكَ لَهُ، لَهُ الْمُلْكُ وَلَهُ الْحَمْدُ وَهُوَ عَلَىٰ كُلِّ شَيْءٍ قَدِيرٌ،',
      'رَبِّ أَسْأَلُكَ خَيْرَ مَا فِي هَٰذِهِ اللَّيْلَةِ وَخَيْرَ مَا بَعْدَهَا، وَأَعُوذُ بِكَ مِنْ شَرِّ مَا فِي هَٰذِهِ اللَّيْلَةِ وَشَرِّ مَا بَعْدَهَا،',
      'رَبِّ أَعُوذُ بِكَ مِنَ الْكَسَلِ وَسُوءِ الْكِبَرِ، رَبِّ أَعُوذُ بِكَ مِنْ عَذَابٍ فِي النَّارِ وَعَذَابٍ فِي الْقَبْرِ'],
      en: 'We have reached the evening, and the dominion belongs to Allah, and praise is to Allah… My Lord, I ask You for the good of this night and what follows it, and seek refuge in You from the evil of this night and what follows it…',
      src: 'Muslim 2723', n: 1 },
    { ar: ['اللَّهُمَّ بِكَ أَمْسَيْنَا، وَبِكَ أَصْبَحْنَا،', 'وَبِكَ نَحْيَا، وَبِكَ نَمُوتُ، وَإِلَيْكَ الْمَصِيرُ'],
      en: 'O Allah, by You we reach the evening and by You we reach the morning, by You we live and by You we die, and to You is the final return.',
      src: 'Tirmidhi 3391', n: 1 },
    ISTIGHFAR_SAYYID,
    BISMILLAH_LA_YADURR,
    RADITU,
    { ar: ['أَعُوذُ بِكَلِمَاتِ اللَّهِ التَّامَّاتِ مِنْ شَرِّ مَا خَلَقَ'],
      en: 'I seek refuge in the perfect words of Allah from the evil of what He has created.',
      src: 'Muslim 2709', n: 3 },
    AFINI,
    HASBIYA,
    Object.assign({}, KURSI, { n: 1 }),
    ...quls(3, 'Abu Dawud 5082'),
    SUBHAN_BIHAMDIH,
  ];

  const afterPrayer = [
    { ar: ['أَسْتَغْفِرُ اللَّهَ'], en: 'I ask Allah for forgiveness.', src: 'Muslim 591', n: 3 },
    { ar: ['اللَّهُمَّ أَنْتَ السَّلَامُ وَمِنْكَ السَّلَامُ،', 'تَبَارَكْتَ يَا ذَا الْجَلَالِ وَالْإِكْرَامِ'],
      en: 'O Allah, You are Peace and from You is peace. Blessed are You, Owner of majesty and honour.',
      src: 'Muslim 591', n: 1 },
    { ar: ['لَا إِلَٰهَ إِلَّا اللَّهُ وَحْدَهُ لَا شَرِيكَ لَهُ، لَهُ الْمُلْكُ وَلَهُ الْحَمْدُ وَهُوَ عَلَىٰ كُلِّ شَيْءٍ قَدِيرٌ،',
      'اللَّهُمَّ لَا مَانِعَ لِمَا أَعْطَيْتَ، وَلَا مُعْطِيَ لِمَا مَنَعْتَ، وَلَا يَنْفَعُ ذَا الْجَدِّ مِنْكَ الْجَدُّ'],
      en: 'There is no god but Allah alone, with no partner… O Allah, none can withhold what You give, none can give what You withhold, and no wealth avails its owner against You.',
      src: 'Bukhari 844, Muslim 593', n: 1 },
    { ar: ['سُبْحَانَ اللَّهِ'], en: 'Glory be to Allah.', src: 'Muslim 597', n: 33 },
    { ar: ['الْحَمْدُ لِلَّهِ'], en: 'Praise be to Allah.', src: 'Muslim 597', n: 33 },
    { ar: ['اللَّهُ أَكْبَرُ'], en: 'Allah is the Greatest.', src: 'Muslim 597', n: 33 },
    Object.assign({}, TAHLIL, { n: 1, src: 'Muslim 597', en: 'To complete the hundred: ' + TAHLIL.en }),
    Object.assign({}, KURSI, { n: 1, src: 'Al-Baqarah 255  ·  An-Nasa\'i, al-Kubra' }),
    { ar: ['اللَّهُمَّ أَعِنِّي عَلَىٰ ذِكْرِكَ وَشُكْرِكَ وَحُسْنِ عِبَادَتِكَ'],
      en: 'O Allah, help me to remember You, to thank You and to worship You well.',
      src: 'Abu Dawud 1522', n: 1 },
    ...quls(1, 'Abu Dawud 1523'),
  ];

  const sleep = [
    { ar: ['بِاسْمِكَ اللَّهُمَّ أَمُوتُ وَأَحْيَا'], en: 'In Your name, O Allah, I die and I live.', src: 'Bukhari 6324', n: 1 },
    Object.assign({}, KURSI, { n: 1, src: 'Al-Baqarah 255  ·  Bukhari 2311' }),
    { ar: ['آمَنَ الرَّسُولُ بِمَا أُنزِلَ إِلَيْهِ مِن رَّبِّهِ وَالْمُؤْمِنُونَ ۚ كُلٌّ آمَنَ بِاللَّهِ وَمَلَائِكَتِهِ وَكُتُبِهِ وَرُسُلِهِ',
      'لَا نُفَرِّقُ بَيْنَ أَحَدٍ مِّن رُّسُلِهِ ۚ وَقَالُوا سَمِعْنَا وَأَطَعْنَا ۖ غُفْرَانَكَ رَبَّنَا وَإِلَيْكَ الْمَصِيرُ',
      'لَا يُكَلِّفُ اللَّهُ نَفْسًا إِلَّا وُسْعَهَا ۚ لَهَا مَا كَسَبَتْ وَعَلَيْهَا مَا اكْتَسَبَتْ ۗ',
      'رَبَّنَا لَا تُؤَاخِذْنَا إِن نَّسِينَا أَوْ أَخْطَأْنَا ۚ رَبَّنَا وَلَا تَحْمِلْ عَلَيْنَا إِصْرًا كَمَا حَمَلْتَهُ عَلَى الَّذِينَ مِن قَبْلِنَا ۚ',
      'رَبَّنَا وَلَا تُحَمِّلْنَا مَا لَا طَاقَةَ لَنَا بِهِ ۖ وَاعْفُ عَنَّا وَاغْفِرْ لَنَا وَارْحَمْنَا ۚ أَنتَ مَوْلَانَا فَانصُرْنَا عَلَى الْقَوْمِ الْكَافِرِينَ'],
      en: 'The last two verses of al-Baqarah: The Messenger believes in what was sent down to him from his Lord, and so do the believers…',
      src: 'Al-Baqarah 285–286  ·  Bukhari 5009', n: 1 },
    ...quls(3, 'Bukhari 5017'),
    { ar: ['سُبْحَانَ اللَّهِ'], en: 'Glory be to Allah.', src: 'Bukhari 3705, Muslim 2727', n: 33 },
    { ar: ['الْحَمْدُ لِلَّهِ'], en: 'Praise be to Allah.', src: 'Bukhari 3705, Muslim 2727', n: 33 },
    { ar: ['اللَّهُ أَكْبَرُ'], en: 'Allah is the Greatest.', src: 'Bukhari 3705, Muslim 2727', n: 34 },
    { ar: ['اللَّهُمَّ قِنِي عَذَابَكَ يَوْمَ تَبْعَثُ عِبَادَكَ'],
      en: 'O Allah, protect me from Your punishment on the day You resurrect Your servants.',
      src: 'Abu Dawud 5045', n: 3 },
  ];

  const CATEGORIES = [
    { id: 'morning', name: 'Morning', title: 'Morning athkar', items: morning },
    { id: 'evening', name: 'Evening', title: 'Evening athkar', items: evening },
    { id: 'after', name: 'After prayer', title: 'After prayer', items: afterPrayer },
    { id: 'sleep', name: 'Before sleep', title: 'Before sleep', items: sleep },
  ];

  const TASBIH = [
    { id: 'subhan', name: 'SubhanAllah', ar: 'سُبْحَانَ اللَّهِ' },
    { id: 'hamd', name: 'Alhamdulillah', ar: 'الْحَمْدُ لِلَّهِ' },
    { id: 'akbar', name: 'Allahu Akbar', ar: 'اللَّهُ أَكْبَرُ' },
    { id: 'tahlil', name: 'La ilaha illallah', ar: 'لَا إِلَٰهَ إِلَّا اللَّهُ' },
    { id: 'istighfar', name: 'Astaghfirullah', ar: 'أَسْتَغْفِرُ اللَّهَ' },
  ];

  return { CATEGORIES, TASBIH };
});
