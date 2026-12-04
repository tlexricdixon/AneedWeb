# Export in the original trusted Colab training session only

## Native notebook bundle

`ANEED_Native_Lobe_Export.ipynb` produces `emotion.native.json`, `intent.native.json`, their sibling `*.reference.json` files, and `export.manifest.json`. Keep the five original files together. Set `BabyAi__EmotionPath` and `BabyAi__IntentPath` to the respective native files and restart. The loader checks file sizes and SHA-256, maps sklearn coefficient orientations, and requires maximum absolute probability error ≤ 1e-6 across every supplied output. Emotion compares both selected and shared heads on normalized CLAP embeddings; the inference endpoint returns the selected scores (0.5 decision cutoff, no custom thresholds in this export). Intent concatenates the independently normalized word and `char_wb` blocks, then evaluates intent, action-score and listener sentiment heads with the exported thresholds. Action scores are informational; there is no SAM command path. `/api/brain/status` reports the reference counts and measured maximum errors.

## Alternative combined export format

In the original ANEED/TLex notebook, after training or loading **your own** trusted joblib files, export the fitted objects. Do not copy joblib to the server or unpickle third-party files. The repository does not establish the notebooks' Python variable names, label order, winning per-label estimator, text preprocessing, or generation architecture. Bind the arguments below to the actual fitted objects, not guessed defaults. Do not export AGNI. The cell needs NumPy and sklearn in Colab only.

```python
import numpy as np, json
from sklearn.linear_model import LogisticRegression
from sklearn.neural_network import MLPClassifier
from sklearn.preprocessing import StandardScaler
from sklearn.feature_extraction.text import TfidfVectorizer

def export(path, lobe, run, models, heads, examples, original_predict, scaler=None, vec=None):
	# models: ordered unique fitted estimators (reuse one network index for shared heads).
	# heads: [{label,network,output,threshold,meaning}] in notebook prediction order.
	# examples: real pre-vectorizer strings for intent or pre-scaler raw CLAP vectors.
	# original_predict(example): run the ORIGINAL notebook pipeline and return the
	# selected class probabilities in heads order, NOT this cell's reconstruction.
	nets = []
	for m in models:
		if isinstance(m, LogisticRegression):
			binary = len(m.classes_) == 2
			if not binary and (m.solver=='liblinear' or getattr(m,'multi_class',None)=='ovr'):
				raise ValueError('multiclass OvR normalization is not supported in v1')
			if binary and getattr(m,'multi_class',None)=='multinomial':
				raise ValueError('binary multinomial needs a different probability transform')
			layers = [(m.coef_.T, m.intercept_, 'logistic' if binary else 'softmax')]
		elif isinstance(m, MLPClassifier):
			layers = [(w,b,m.out_activation_ if i==m.n_layers_-2 else m.activation)
					  for i,(w,b) in enumerate(zip(m.coefs_,m.intercepts_))]
		else: raise ValueError(type(m))
		nets.append({'layers':[dict(weights=w.tolist(),bias=b.tolist(),activation=a) for w,b,a in layers]})
	d = models[0].n_features_in_
	assert all(m.n_features_in_ == d for m in models)
	assert scaler is None or isinstance(scaler,StandardScaler)
	mean = scaler.mean_ if scaler is not None and scaler.with_mean else np.zeros(d)
	scale = scaler.scale_ if scaler is not None and scaler.with_std else np.ones(d)
	tf = None
	if vec is not None:
		assert isinstance(vec,TfidfVectorizer) and vec.analyzer=='word' and vec.token_pattern==r'(?u)\b\w\w+\b'
		assert vec.stop_words is None and vec.strip_accents is None and vec.tokenizer is None and vec.preprocessor is None
		tf=dict(vocabulary={k:int(i) for k,i in vec.vocabulary_.items()},idf=(vec.idf_ if vec.use_idf else np.ones(d)).tolist(),
				lowercase=vec.lowercase,minN=vec.ngram_range[0],maxN=vec.ngram_range[1],sublinear=vec.sublinear_tf,
				binary=vec.binary,norm=vec.norm or 'none',tokenPattern=vec.token_pattern)
	refs=[dict(text=x if vec is not None else None,features=None if vec is not None else np.asarray(x).tolist(),
			   probabilities=np.asarray(original_predict(x),dtype=float).reshape(-1).tolist()) for x in examples]
	assert refs and (lobe=='intent')==(tf is not None)
	artifact=dict(version=1,family='TLex',lobe=lobe,run=run,dimension=int(d),mean=mean.tolist(),scale=scale.tolist(),
				  tfidf=tf,networks=nets,heads=heads,references=refs)
	with open(path,'w',encoding='utf-8') as f: json.dump(artifact,f,allow_nan=False)
```

For `runs/tlex-music-09/emotion_models.joblib`, supply raw catalog embeddings as examples and select the notebook's winning model/output for each emotion, with `meaning='songEmotion'`. For `runs/tlex-intent-emotion-02/tlex-heads.joblib`, supply original text examples and fitted vectorizer, distinguishing `listenerState`, `requestedMusic` and other `intent` labels. For binary single-output sigmoid the portable output 0 means probability of `classes_[1]`, **not** class 0. For multilabel MLP map columns using the fitted training labels; for softmax use `classes_`. Export native decision thresholds, not sample predictions as thresholds. Include zero/OOV text, repeated words, punctuation, non-ASCII text, and multiple real positive/negative examples. Unsupported preprocessing or a parity mismatch requires extending the format, not disabling verification. JSON matrices are `[input][output]`; identity mean/scale are 0/1. Native loading runs all examples through preprocessing and the actual provider, requiring absolute probability error ≤ 1e-6 for every head. Fixture checks are not a replacement for these notebook references.
